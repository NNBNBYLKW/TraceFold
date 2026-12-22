using System.Buffers.Binary;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Win32.SafeHandles;
using TraceFold.Media.Application.Activity;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Domain.Processing;
using TraceFold.Media.Infrastructure.Filesystem;
using TraceFold.Media.Infrastructure.Settings;
using TraceFold.Media.Infrastructure.Spaces;

namespace TraceFold.Media.Infrastructure.Persistence;

internal sealed record PreprocessingHistoryOutputLocationAuthority(
    Guid JobId,
    Guid InboxItemId,
    string WorkDirectory,
    string JobDirectoryPath,
    string FilePath,
    string OutputRelativePath,
    string OutputFilename,
    long Size,
    DateTimeOffset LastWriteTimeUtc,
    string Sha256,
    long DurationTicks,
    bool HasVideo,
    bool HasAudio)
{
    internal bool Matches(PreprocessingHistoryOutputLocationAuthority other) =>
        JobId == other.JobId
        && InboxItemId == other.InboxItemId
        && PathEquals(WorkDirectory, other.WorkDirectory)
        && PathEquals(JobDirectoryPath, other.JobDirectoryPath)
        && PathEquals(FilePath, other.FilePath)
        && StringComparer.OrdinalIgnoreCase.Equals(
            OutputRelativePath,
            other.OutputRelativePath)
        && StringComparer.OrdinalIgnoreCase.Equals(
            OutputFilename,
            other.OutputFilename)
        && Size == other.Size
        && LastWriteTimeUtc == other.LastWriteTimeUtc
        && StringComparer.Ordinal.Equals(Sha256, other.Sha256)
        && DurationTicks == other.DurationTicks
        && HasVideo == other.HasVideo
        && HasAudio == other.HasAudio;

    private static bool PathEquals(string first, string second) =>
        StringComparer.OrdinalIgnoreCase.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(first)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(second)));
}

internal interface IPreprocessingHistoryOutputLocationAuthority
{
    ValueTask<PreprocessingHistoryOutputLocationAuthority?> ReadAsync(
        PreprocessingHistoryOutputLocationRequest request,
        CancellationToken cancellationToken);
}

public sealed class EfPreprocessingHistoryOutputLocationStore
    : IPreprocessingHistoryOutputLocator
{
    private const string ProviderDateTimeOffsetFormat =
        "yyyy-MM-dd HH:mm:ss.FFFFFFFzzz";
    private const string PartialFilename = "merged.partial.mp4";

    private readonly IPreprocessingHistoryOutputLocationAuthority _authority;

    public EfPreprocessingHistoryOutputLocationStore(
        IReadOnlyDiagnosticDbContextFactory contextFactory,
        IDirectorySettingsBoundary? directorySettingsBoundary = null)
        : this(new EfOutputLocationAuthority(
            contextFactory,
            directorySettingsBoundary))
    {
    }

    internal EfPreprocessingHistoryOutputLocationStore(
        IPreprocessingHistoryOutputLocationAuthority authority)
    {
        _authority = authority
            ?? throw new ArgumentNullException(nameof(authority));
    }

    public async Task<IPreprocessingHistoryOutputLocationLease?>
        TryAcquireAsync(
            PreprocessingHistoryOutputLocationRequest request,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.JobId == Guid.Empty
            || request.InboxItemId == Guid.Empty
            || request.Output is null)
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            PreprocessingHistoryOutputLocationAuthority? before =
                await _authority.ReadAsync(request, cancellationToken);
            if (before is null)
            {
                return null;
            }

            OutputDirectoryChain? chain = null;
            FileStream? stream = null;
            try
            {
                chain = OutputDirectoryChain.Open(before, cancellationToken);
                ControlledReparseGuard.RejectPath(
                    before.WorkDirectory,
                    before.FilePath,
                    includeCandidate: true);
                string fileCanonicalPath = Path.Combine(
                    chain.JobCanonicalPath,
                    before.OutputFilename);
                stream = new FileStream(
                    fileCanonicalPath,
                    new FileStreamOptions
                    {
                        Mode = FileMode.Open,
                        Access = FileAccess.Read,
                        Share = FileShare.Read,
                        Options = FileOptions.Asynchronous
                            | FileOptions.SequentialScan
                    });
                RootIdentity? fileIdentity =
                    await VerifyPhysicalAsync(
                        stream,
                        before,
                        chain,
                        expectedFileIdentity: null,
                        verifyHash: true,
                        cancellationToken);
                if (fileIdentity is null)
                {
                    return null;
                }

                var lease = new OutputLocationLease(
                    this,
                    request,
                    before,
                    chain,
                    stream,
                    fileIdentity);
                chain = null;
                stream = null;
                return lease;
            }
            finally
            {
                try
                {
                    if (stream is not null)
                    {
                        await stream.DisposeAsync();
                    }
                }
                finally
                {
                    chain?.Dispose();
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception error) when (IsExpectedUnavailableFailure(error))
        {
            return null;
        }
    }

    private static bool IsExpectedUnavailableFailure(Exception error) =>
        error is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException
            or System.Security.SecurityException
            or Win32Exception
            or DllNotFoundException
            or EntryPointNotFoundException
            or CryptographicException
            or SpaceClaimException
            or ControlledPathException
            or ManagedDirectorySettingsException;

    private static async Task<RootIdentity?> VerifyPhysicalAsync(
        FileStream stream,
        PreprocessingHistoryOutputLocationAuthority authority,
        OutputDirectoryChain chain,
        RootIdentity? expectedFileIdentity,
        bool verifyHash,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!chain.Validate()
            || !chain.ValidateOriginalPaths()
            || !chain.IsSameVolume())
        {
            return null;
        }

        string expectedCanonicalPath = Path.Combine(
            chain.JobCanonicalPath,
            authority.OutputFilename);
        if (!StringComparer.OrdinalIgnoreCase.Equals(
                Path.GetDirectoryName(
                    Path.TrimEndingDirectorySeparator(
                        Path.GetFullPath(expectedCanonicalPath))),
                Path.TrimEndingDirectorySeparator(
                    Path.GetFullPath(chain.JobCanonicalPath))))
        {
            return null;
        }

        long lengthBefore = stream.Length;
        DateTimeOffset lastWriteBefore =
            ReadLastWriteTimeUtc(stream.SafeFileHandle);
        RootIdentity identityBefore =
            Win32RootIdentityResolver.ReadExactRegularFileIdentity(
                stream,
                expectedCanonicalPath);
        ControlledReparseGuard.RejectPath(
            authority.WorkDirectory,
            authority.FilePath,
            includeCandidate: true);
        RootIdentity rawPathIdentity =
            await ReadRawPathFileIdentityAsync(
                authority.FilePath,
                expectedCanonicalPath,
                cancellationToken);
        if (lengthBefore != authority.Size
            || lastWriteBefore != authority.LastWriteTimeUtc
            || identityBefore.VolumeSerialNumber
                != chain.WorkIdentity.VolumeSerialNumber
            || rawPathIdentity != identityBefore
            || expectedFileIdentity is not null
                && identityBefore != expectedFileIdentity)
        {
            return null;
        }

        if (verifyHash)
        {
            stream.Position = 0;
            string sha256 = Convert.ToHexString(
                await SHA256.HashDataAsync(stream, cancellationToken));
            stream.Position = 0;
            if (!StringComparer.OrdinalIgnoreCase.Equals(
                    sha256,
                    authority.Sha256))
            {
                return null;
            }
        }

        long lengthAfter = stream.Length;
        DateTimeOffset lastWriteAfter =
            ReadLastWriteTimeUtc(stream.SafeFileHandle);
        RootIdentity identityAfter =
            Win32RootIdentityResolver.ReadExactRegularFileIdentity(
                stream,
                expectedCanonicalPath);
        ControlledReparseGuard.RejectPath(
            authority.WorkDirectory,
            authority.FilePath,
            includeCandidate: true);
        return (
            lengthAfter == authority.Size
            && lastWriteAfter == authority.LastWriteTimeUtc
            && identityAfter == identityBefore
            && chain.Validate()
            && chain.ValidateOriginalPaths())
                ? identityAfter
                : null;
    }

    private static async Task<RootIdentity>
        ReadRawPathFileIdentityAsync(
            string path,
            string expectedCanonicalPath,
            CancellationToken cancellationToken)
    {
        await using var reopened = new FileStream(
            path,
            new FileStreamOptions
            {
                Mode = FileMode.Open,
                Access = FileAccess.Read,
                Share = FileShare.Read,
                Options = FileOptions.Asynchronous
                    | FileOptions.SequentialScan
            });
        cancellationToken.ThrowIfCancellationRequested();
        return Win32RootIdentityResolver
            .ReadExactRegularFileIdentity(
                reopened,
                expectedCanonicalPath);
    }

    private static DateTimeOffset ReadLastWriteTimeUtc(
        SafeFileHandle handle) =>
        new(
            DateTime.SpecifyKind(
                File.GetLastWriteTimeUtc(handle),
                DateTimeKind.Utc));

    private sealed class OutputLocationLease(
        EfPreprocessingHistoryOutputLocationStore owner,
        PreprocessingHistoryOutputLocationRequest request,
        PreprocessingHistoryOutputLocationAuthority authority,
        OutputDirectoryChain chain,
        FileStream stream,
        RootIdentity fileIdentity)
        : IPreprocessingHistoryOutputLocationLease
    {
        private readonly SemaphoreSlim _gate = new(1, 1);
        private bool _disposed;

        public string FilePath => authority.FilePath;

        public string DirectoryPath => authority.JobDirectoryPath;

        public async Task<bool> RevalidateAsync(
            CancellationToken cancellationToken)
        {
            await _gate.WaitAsync(cancellationToken);
            try
            {
                if (_disposed)
                {
                    return false;
                }

                PreprocessingHistoryOutputLocationAuthority? before =
                    await owner._authority.ReadAsync(
                        request,
                        cancellationToken);
                if (before is null || !authority.Matches(before))
                {
                    return false;
                }
                if (await VerifyPhysicalAsync(
                        stream,
                        before,
                        chain,
                        fileIdentity,
                        verifyHash: false,
                        cancellationToken) is null)
                {
                    return false;
                }

                return true;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception error) when (
                IsExpectedUnavailableFailure(error))
            {
                return false;
            }
            finally
            {
                _gate.Release();
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _gate.WaitAsync();
            try
            {
                if (_disposed)
                {
                    return;
                }
                _disposed = true;
                try
                {
                    await stream.DisposeAsync();
                }
                finally
                {
                    chain.Dispose();
                }
            }
            finally
            {
                _gate.Release();
            }
        }
    }

    private sealed class EfOutputLocationAuthority(
        IReadOnlyDiagnosticDbContextFactory contextFactory,
        IDirectorySettingsBoundary? directorySettingsBoundary)
        : IPreprocessingHistoryOutputLocationAuthority
    {
        public async ValueTask<PreprocessingHistoryOutputLocationAuthority?>
            ReadAsync(
                PreprocessingHistoryOutputLocationRequest request,
                CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await using MediaDesktopDbContext context =
                await contextFactory.CreateDbContextAsync(cancellationToken);
            var row = await (
                from job in context.ProcessingJobs.AsNoTracking()
                join plan in context.ProcessingPlans.AsNoTracking()
                    on job.PlanId equals plan.Id
                join output in context.ProcessedOutputs.AsNoTracking()
                    on job.Id equals output.JobId
                join inbox in context.InboxItems.AsNoTracking()
                    on job.InboxItemId equals inbox.Id
                from settings in context.AppSettings.AsNoTracking()
                where settings.Id == 1
                    && job.Id == request.JobId
                    && job.InboxItemId == request.InboxItemId
                    && job.Status == ProcessingJobStatus.Succeeded
                    && job.ActiveInboxItemId == null
                    && inbox.Id == request.InboxItemId
                    && plan.InboxItemId == request.InboxItemId
                    && output.InboxItemId == request.InboxItemId
                    && output.ActiveInboxItemId == request.InboxItemId
                    && output.IsValid
                select new
                {
                    JobId = job.Id,
                    InboxItemId = job.InboxItemId,
                    settings.InboxDirectory,
                    settings.LibraryDirectory,
                    settings.WorkDirectory,
                    plan.WorkDirectoryRelativePath,
                    plan.OutputFilename,
                    output.RelativePath,
                    output.Size,
                    output.LastWriteTimeUtc,
                    output.Sha256,
                    output.DurationTicks,
                    output.HasVideo,
                    output.HasAudio
                })
                .SingleOrDefaultAsync(cancellationToken);
            if (row is null)
            {
                return null;
            }

            if (directorySettingsBoundary is not null)
            {
                using DirectorySettingsBoundaryCheck check =
                    directorySettingsBoundary.Check(
                        new LibraryFolders(
                            row.InboxDirectory,
                            row.LibraryDirectory,
                            row.WorkDirectory),
                        cancellationToken);
                if (!check.Result.Succeeded
                    || check.Result.Folders is null)
                {
                    return null;
                }
            }

            return CreateAuthority(
                request.Output,
                row.JobId,
                row.InboxItemId,
                row.WorkDirectory,
                row.WorkDirectoryRelativePath,
                row.OutputFilename,
                row.RelativePath,
                row.Size,
                row.LastWriteTimeUtc,
                row.Sha256,
                row.DurationTicks,
                row.HasVideo,
                row.HasAudio);
        }
    }

    private static PreprocessingHistoryOutputLocationAuthority?
        CreateAuthority(
            PreprocessingHistoryOutput requested,
            Guid jobId,
            Guid inboxItemId,
            string workDirectory,
            string planWorkDirectoryRelativePath,
            string outputFilename,
            string storedOutputRelativePath,
            long size,
            DateTimeOffset lastWriteTimeUtc,
            string sha256,
            long durationTicks,
            bool hasVideo,
            bool hasAudio)
    {
        if (!TryNormalizeAbsolute(workDirectory, out string work)
            || !IsSafeOutputFilename(outputFilename)
            || size <= 0
            || durationTicks <= 0
            || !hasVideo
            || !hasAudio
            || !IsSha256(sha256))
        {
            return null;
        }

        string expectedJobRelativePath = Path.Combine(
            ".tracefold",
            "processing",
            jobId.ToString("N"));
        if (!StringComparer.OrdinalIgnoreCase.Equals(
                planWorkDirectoryRelativePath,
                expectedJobRelativePath))
        {
            return null;
        }

        string processingRoot = Path.Combine(
            work,
            ".tracefold",
            "processing");
        string jobDirectory;
        string filePath;
        string outputRelativePath;
        try
        {
            jobDirectory = ControlledPathGuard.RequireDescendant(
                processingRoot,
                Path.Combine(work, planWorkDirectoryRelativePath));
            if (!StringComparer.OrdinalIgnoreCase.Equals(
                    Path.GetDirectoryName(jobDirectory),
                    Path.TrimEndingDirectorySeparator(processingRoot))
                || !StringComparer.OrdinalIgnoreCase.Equals(
                    Path.GetFileName(jobDirectory),
                    jobId.ToString("N")))
            {
                return null;
            }

            filePath = ControlledPathGuard.RequireDirectChild(
                jobDirectory,
                Path.Combine(jobDirectory, outputFilename));
            outputRelativePath = Path.GetRelativePath(work, filePath);
            if (!StringComparer.OrdinalIgnoreCase.Equals(
                    storedOutputRelativePath,
                    outputRelativePath))
            {
                return null;
            }
        }
        catch (Exception error) when (
            error is ArgumentException
                or NotSupportedException
                or PathTooLongException
                or ControlledPathException)
        {
            return null;
        }

        DateTimeOffset? parsedStoredLastWriteTime =
            TryParseProviderDateTimeOffset(
                requested.StoredLastWriteTimeUtc);
        if (parsedStoredLastWriteTime is null
            || parsedStoredLastWriteTime != lastWriteTimeUtc
            || requested.LastWriteTimeUtc != lastWriteTimeUtc
            || !StringComparer.OrdinalIgnoreCase.Equals(
                requested.RelativePath,
                outputRelativePath)
            || requested.Size != size
            || !StringComparer.OrdinalIgnoreCase.Equals(
                requested.Sha256,
                sha256)
            || requested.DurationTicks != durationTicks
            || requested.HasVideo != hasVideo
            || requested.HasAudio != hasAudio
            || !requested.IsValid)
        {
            return null;
        }

        return new PreprocessingHistoryOutputLocationAuthority(
            jobId,
            inboxItemId,
            work,
            jobDirectory,
            filePath,
            outputRelativePath,
            outputFilename,
            size,
            lastWriteTimeUtc,
            sha256,
            durationTicks,
            hasVideo,
            hasAudio);
    }

    private static bool TryNormalizeAbsolute(
        string value,
        out string normalized)
    {
        normalized = string.Empty;
        try
        {
            if (string.IsNullOrWhiteSpace(value)
                || !Path.IsPathFullyQualified(value))
            {
                return false;
            }
            normalized = Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(value));
            return true;
        }
        catch (Exception error) when (
            error is ArgumentException
                or NotSupportedException
                or PathTooLongException)
        {
            return false;
        }
    }

    private static bool IsSafeOutputFilename(string filename) =>
        !string.IsNullOrWhiteSpace(filename)
        && !Path.IsPathRooted(filename)
        && filename is not ("." or "..")
        && StringComparer.Ordinal.Equals(
            Path.GetFileName(filename),
            filename)
        && filename.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
        && StringComparer.OrdinalIgnoreCase.Equals(
            Path.GetExtension(filename),
            ".mp4")
        && !StringComparer.OrdinalIgnoreCase.Equals(
            filename,
            PartialFilename);

    private static bool IsSha256(string value) =>
        value is { Length: 64 }
        && value.All(Uri.IsHexDigit);

    private static DateTimeOffset? TryParseProviderDateTimeOffset(
        string value) =>
        DateTimeOffset.TryParseExact(
            value,
            ProviderDateTimeOffsetFormat,
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out DateTimeOffset parsed)
                ? parsed
                : null;

    private sealed class OutputDirectoryChain : IDisposable
    {
        private const uint FileListDirectory = 0x00000001;
        private const uint FileReadAttributes = 0x00000080;
        private const uint FileShareRead = 0x00000001;
        private const uint FileShareWrite = 0x00000002;
        private const uint OpenExisting = 3;
        private const uint FileFlagBackupSemantics = 0x02000000;
        private const uint FileFlagOpenReparsePoint = 0x00200000;
        private const uint FileAttributeDirectory = 0x00000010;
        private const uint FileAttributeReparsePoint = 0x00000400;

        private readonly List<LockedDirectory> _directories;
        private readonly LockedDirectory _work;
        private readonly LockedDirectory _job;

        private OutputDirectoryChain(
            List<LockedDirectory> directories,
            LockedDirectory work,
            LockedDirectory job)
        {
            _directories = directories;
            _work = work;
            _job = job;
        }

        internal RootIdentity WorkIdentity => _work.Identity;

        internal string JobCanonicalPath => _job.CanonicalPath;

        internal static OutputDirectoryChain Open(
            PreprocessingHistoryOutputLocationAuthority authority,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directories = new List<LockedDirectory>(4);
            try
            {
                string workPath = authority.WorkDirectory;
                string tracefoldPath = Path.Combine(
                    workPath,
                    ".tracefold");
                string processingPath = Path.Combine(
                    tracefoldPath,
                    "processing");
                string jobPath = Path.Combine(
                    processingPath,
                    authority.JobId.ToString("N"));
                if (!StringComparer.OrdinalIgnoreCase.Equals(
                        Path.TrimEndingDirectorySeparator(
                            Path.GetFullPath(jobPath)),
                        Path.TrimEndingDirectorySeparator(
                            Path.GetFullPath(
                                authority.JobDirectoryPath))))
                {
                    throw new IOException(
                        "processing_history.output_job_path_changed");
                }

                LockedDirectory work = OpenDirectoryLineage(
                    workPath,
                    directories,
                    cancellationToken);
                RequireSupportedFileSystem(work.Handle);

                LockedDirectory tracefold = OpenLockedDirectory(
                    tracefoldPath,
                    Path.Combine(work.CanonicalPath, ".tracefold"));
                directories.Add(tracefold);
                LockedDirectory processing = OpenLockedDirectory(
                    processingPath,
                    Path.Combine(tracefold.CanonicalPath, "processing"));
                directories.Add(processing);
                LockedDirectory job = OpenLockedDirectory(
                    jobPath,
                    Path.Combine(
                        processing.CanonicalPath,
                        authority.JobId.ToString("N")));
                directories.Add(job);

                if (work.Identity.VolumeSerialNumber
                        != job.Identity.VolumeSerialNumber)
                {
                    throw new IOException(
                        "processing_history.output_cross_volume");
                }
                cancellationToken.ThrowIfCancellationRequested();
                return new OutputDirectoryChain(
                    directories,
                    work,
                    job);
            }
            catch
            {
                foreach (LockedDirectory directory in directories)
                {
                    directory.Dispose();
                }
                throw;
            }
        }

        internal bool Validate()
        {
            foreach (LockedDirectory directory in _directories)
            {
                SafeFileHandle handle = directory.Handle;
                if (handle.IsClosed
                    || handle.IsInvalid
                    || !TryReadAttributes(handle, out FileAttributeTagInfo info)
                    || (info.Attributes & FileAttributeDirectory) == 0
                    || (info.Attributes & FileAttributeReparsePoint) != 0
                    || !StringComparer.OrdinalIgnoreCase.Equals(
                        FinalPath(handle),
                        directory.CanonicalPath)
                    || ReadIdentity(handle) != directory.Identity)
                {
                    return false;
                }
            }
            return true;
        }

        internal bool ValidateOriginalPaths()
        {
            foreach (LockedDirectory expected in _directories)
            {
                LockedDirectory actual = OpenLockedDirectory(
                    expected.Path,
                    expected.CanonicalPath);
                try
                {
                    if (actual.Identity != expected.Identity)
                    {
                        return false;
                    }
                }
                finally
                {
                    actual.Dispose();
                }
            }
            return true;
        }

        internal bool IsSameVolume() =>
            Validate()
            && _directories.All(directory =>
                directory.Identity.VolumeSerialNumber
                    == WorkIdentity.VolumeSerialNumber);

        public void Dispose()
        {
            for (int index = _directories.Count - 1;
                 index >= 0;
                 index--)
            {
                _directories[index].Dispose();
            }
        }

        private static LockedDirectory OpenLockedDirectory(
            string path,
            string? expectedCanonicalPath)
        {
            SafeFileHandle handle = CreateFileW(
                path,
                FileListDirectory | FileReadAttributes,
                FileShareRead | FileShareWrite,
                IntPtr.Zero,
                OpenExisting,
                FileFlagBackupSemantics | FileFlagOpenReparsePoint,
                IntPtr.Zero);
            if (handle.IsInvalid)
            {
                int error = Marshal.GetLastWin32Error();
                handle.Dispose();
                throw new IOException(
                    "processing_history.output_directory_open_failed",
                    new Win32Exception(error));
            }

            try
            {
                if (!TryReadAttributes(
                        handle,
                        out FileAttributeTagInfo info)
                    || (info.Attributes & FileAttributeDirectory) == 0
                    || (info.Attributes & FileAttributeReparsePoint) != 0)
                {
                    throw new IOException(
                        "processing_history.output_directory_invalid");
                }

                string canonical = FinalPath(handle);
                RequireVolumeGuidPath(canonical);
                if (expectedCanonicalPath is not null
                    && !PathEquals(canonical, expectedCanonicalPath))
                {
                    throw new IOException(
                        "processing_history.output_directory_changed");
                }
                return new LockedDirectory(
                    path,
                    handle,
                    canonical,
                    ReadIdentity(handle));
            }
            catch
            {
                handle.Dispose();
                throw;
            }
        }

        private static LockedDirectory OpenDirectoryLineage(
            string workPath,
            List<LockedDirectory> directories,
            CancellationToken cancellationToken)
        {
            string root = Path.GetPathRoot(workPath)
                ?? throw new IOException(
                    "processing_history.output_root_unknown");
            if (string.IsNullOrWhiteSpace(root))
            {
                throw new IOException(
                    "processing_history.output_root_unknown");
            }

            LockedDirectory current = OpenLockedDirectory(
                root,
                expectedCanonicalPath: null);
            directories.Add(current);
            string expectedCanonical = current.CanonicalPath;
            string relative = Path.GetRelativePath(root, workPath);
            if (!StringComparer.Ordinal.Equals(relative, "."))
            {
                foreach (string component in relative.Split(
                             new[]
                             {
                                 Path.DirectorySeparatorChar,
                                 Path.AltDirectorySeparatorChar
                             },
                             StringSplitOptions.RemoveEmptyEntries))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (component is "." or "..")
                    {
                        throw new IOException(
                            "processing_history.output_work_changed");
                    }

                    string inputPath = Path.Combine(
                        current.Path,
                        component);
                    expectedCanonical = Path.Combine(
                        expectedCanonical,
                        component);
                    current = OpenLockedDirectory(
                        inputPath,
                        expectedCanonical);
                    directories.Add(current);
                }
            }

            if (!PathEquals(current.Path, workPath)
                || !PathEquals(current.CanonicalPath, expectedCanonical))
            {
                throw new IOException(
                    "processing_history.output_work_changed");
            }
            return current;
        }

        private static void RequireSupportedFileSystem(
            SafeFileHandle handle)
        {
            var name = new StringBuilder(64);
            if (!GetVolumeInformationByHandleW(
                    handle,
                    null,
                    0,
                    out _,
                    out _,
                    out _,
                    name,
                    (uint)name.Capacity)
                || name.ToString() is not ("NTFS" or "ReFS"))
            {
                throw new IOException(
                    "processing_history.output_filesystem_unsupported");
            }
        }

        private static void RequireVolumeGuidPath(string path)
        {
            const string prefix = @"\\?\Volume{";
            int end = path.IndexOf('}');
            if (!path.StartsWith(
                    prefix,
                    StringComparison.OrdinalIgnoreCase)
                || end < prefix.Length
                || end + 1 >= path.Length
                || path[end + 1] != '\\'
                || !Guid.TryParse(
                    path[prefix.Length..end],
                    out _))
            {
                throw new IOException(
                    "processing_history.output_nonlocal_volume");
            }
        }

        private static RootIdentity ReadIdentity(
            SafeFileHandle handle)
        {
            if (!GetFileInformation(
                    handle,
                    18,
                    out FileIdInfo info,
                    24))
            {
                throw new IOException(
                    "processing_history.output_identity_unknown",
                    new Win32Exception(
                        Marshal.GetLastWin32Error()));
            }

            Span<byte> id = stackalloc byte[16];
            BinaryPrimitives.WriteUInt64LittleEndian(
                id,
                info.FileIdLow);
            BinaryPrimitives.WriteUInt64LittleEndian(
                id[8..],
                info.FileIdHigh);
            return new RootIdentity(
                info.VolumeSerialNumber,
                Convert.ToHexString(id));
        }

        private static bool TryReadAttributes(
            SafeFileHandle handle,
            out FileAttributeTagInfo info) =>
            GetFileInformation(handle, 9, out info, 8);

        private static string FinalPath(
            SafeFileHandle handle)
        {
            var buffer = new StringBuilder(32768);
            uint length = GetFinalPathNameByHandleW(
                handle,
                buffer,
                (uint)buffer.Capacity,
                1);
            if (length == 0 || length >= buffer.Capacity)
            {
                throw new IOException(
                    "processing_history.output_path_unknown",
                    new Win32Exception(
                        Marshal.GetLastWin32Error()));
            }
            return Path.TrimEndingDirectorySeparator(
                buffer.ToString());
        }

        private static bool PathEquals(
            string first,
            string second) =>
            StringComparer.OrdinalIgnoreCase.Equals(
                Path.TrimEndingDirectorySeparator(
                    Path.GetFullPath(first)),
                Path.TrimEndingDirectorySeparator(
                    Path.GetFullPath(second)));

        private sealed record LockedDirectory(
            string Path,
            SafeFileHandle Handle,
            string CanonicalPath,
            RootIdentity Identity)
        {
            internal void Dispose() => Handle.Dispose();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FileIdInfo
        {
            public ulong VolumeSerialNumber;
            public ulong FileIdLow;
            public ulong FileIdHigh;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FileAttributeTagInfo
        {
            public uint Attributes;
            public uint ReparseTag;
        }

        [DllImport(
            "kernel32.dll",
            CharSet = CharSet.Unicode,
            ExactSpelling = true,
            SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(
            string path,
            uint access,
            uint share,
            IntPtr security,
            uint creation,
            uint flags,
            IntPtr template);

        [DllImport(
            "kernel32.dll",
            EntryPoint = "GetFileInformationByHandleEx",
            ExactSpelling = true,
            SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetFileInformation(
            SafeFileHandle handle,
            int informationClass,
            out FileIdInfo info,
            uint size);

        [DllImport(
            "kernel32.dll",
            EntryPoint = "GetFileInformationByHandleEx",
            ExactSpelling = true,
            SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetFileInformation(
            SafeFileHandle handle,
            int informationClass,
            out FileAttributeTagInfo info,
            uint size);

        [DllImport(
            "kernel32.dll",
            CharSet = CharSet.Unicode,
            ExactSpelling = true,
            SetLastError = true)]
        private static extern uint GetFinalPathNameByHandleW(
            SafeFileHandle handle,
            StringBuilder buffer,
            uint length,
            uint flags);

        [DllImport(
            "kernel32.dll",
            CharSet = CharSet.Unicode,
            ExactSpelling = true,
            SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetVolumeInformationByHandleW(
            SafeFileHandle handle,
            StringBuilder? volumeName,
            uint volumeNameLength,
            out uint serial,
            out uint maximumComponentLength,
            out uint flags,
            StringBuilder fileSystemName,
            uint fileSystemNameLength);
    }
}
