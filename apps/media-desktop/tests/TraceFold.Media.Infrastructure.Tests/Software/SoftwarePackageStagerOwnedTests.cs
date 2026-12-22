using System.IO.Compression;
using System.Text;
using TraceFold.Media.Application.Software;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Software;
using TraceFold.Media.Infrastructure.Spaces;
using TraceFold.Media.Infrastructure.Tests.Support;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Software;

[Trait("Effects", "OwnedSoftwareManagedStaging")]
public sealed class SoftwarePackageStagerOwnedTests
{
    [Fact]
    public async Task Precancel_is_propagated_before_requesting_a_work_root()
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("fixture.windows_identity_required");
        CancellationToken token = TestContext.Current.CancellationToken;
        using TestDirectory fixture = TestDirectory.Create();
        string sourcePath = Directory.CreateDirectory(
            Path.Combine(fixture.Path, "source")).FullName;
        await WriteNewAsync(Path.Combine(sourcePath, "tool.exe"),
            [1, 2, 3], token);
        SoftwarePackagePreview source = await InspectAsync(
            sourcePath, SoftwarePackageSourceKind.Directory, token);
        ManagedLease lease = CreateLease(fixture.Path);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new SoftwarePackageStager()
                .StageManagedAsync(lease, source, new SoftwarePreviewLimits(),
                    cancellation.Token).AsTask());

        Assert.Equal(0, lease.WorkRootCalls);
    }

    [Fact]
    public async Task Lease_without_managed_operations_fails_before_source_observation()
    {
        var inspector = new FixedPreviewInspector(
            EmptyDirectoryPreview("never-observed"));
        var lease = new LeaseWithoutOperations();

        SoftwareStagingException failure =
            await Assert.ThrowsAsync<SoftwareStagingException>(() =>
                new SoftwarePackageStager(inspector)
                    .StageManagedAsync(
                        lease,
                        inspector.Preview,
                        new SoftwarePreviewLimits(),
                        TestContext.Current.CancellationToken).AsTask());

        Assert.Equal(SoftwareStagingErrorCode.LeaseRequired, failure.Code);
        Assert.Equal(SoftwareStagingPhase.AcquireOperation, failure.Phase);
        Assert.Equal(0, inspector.InspectCalls);
        Assert.Null(failure.OperationId);
        Assert.Null(failure.RetainedOperation);
    }

    [Fact]
    public async Task Source_change_before_mint_is_rejected_without_requesting_work()
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("fixture.windows_identity_required");
        CancellationToken token = TestContext.Current.CancellationToken;
        using TestDirectory fixture = TestDirectory.Create();
        string sourcePath = Directory.CreateDirectory(
            Path.Combine(fixture.Path, "source")).FullName;
        string filePath = Path.Combine(sourcePath, "payload.bin");
        await WriteNewAsync(filePath, [1, 2, 3], token);
        SoftwarePackagePreview source = await InspectAsync(
            sourcePath, SoftwarePackageSourceKind.Directory, token);
        await RewriteWithShareNoneAsync(filePath, [4, 5, 6], token);
        ManagedLease lease = CreateLease(fixture.Path);

        SoftwareStagingException failure =
            await Assert.ThrowsAsync<SoftwareStagingException>(() =>
                new SoftwarePackageStager()
                    .StageManagedAsync(lease, source, new SoftwarePreviewLimits(),
                        token).AsTask());

        Assert.Equal(SoftwareStagingErrorCode.SourceChanged, failure.Code);
        Assert.Equal(SoftwareStagingPhase.ValidateSource, failure.Phase);
        Assert.Equal(0, lease.WorkRootCalls);
        Assert.Equal([4, 5, 6], await File.ReadAllBytesAsync(filePath, token));
    }

    [Fact]
    public async Task Source_overlapping_the_managed_work_tree_is_rejected_before_mint()
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("fixture.windows_identity_required");
        CancellationToken token = TestContext.Current.CancellationToken;
        using TestDirectory fixture = TestDirectory.Create();
        Directory.CreateDirectory(Path.Combine(
            fixture.Path, SpaceDescriptorContract.WorkDirectory));
        await WriteNewAsync(Path.Combine(fixture.Path, "source.bin"),
            [1, 2, 3], token);
        SoftwarePackagePreview source = await InspectAsync(
            fixture.Path, SoftwarePackageSourceKind.Directory, token);
        ManagedLease lease = new(ResolveSnapshot(fixture.Path), operation: null);

        SoftwareStagingException failure =
            await Assert.ThrowsAsync<SoftwareStagingException>(() =>
                new SoftwarePackageStager()
                    .StageManagedAsync(lease, source, new SoftwarePreviewLimits(),
                        token).AsTask());

        Assert.Equal(SoftwareStagingErrorCode.SourceOverlap, failure.Code);
        Assert.Equal(SoftwareStagingPhase.ValidateOperation, failure.Phase);
        Assert.Equal(0, lease.WorkRootCalls);
        Assert.Empty(Directory.EnumerateDirectories(
            Path.Combine(fixture.Path, SpaceDescriptorContract.WorkDirectory)));
    }

    [Fact]
    public async Task Directory_stage_copies_the_complete_tree_and_preserves_the_source()
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("fixture.windows_identity_required");
        CancellationToken token = TestContext.Current.CancellationToken;
        using TestDirectory fixture = TestDirectory.Create();
        string sourcePath = CreateDirectorySource(fixture.Path);
        byte[] first = [1, 2, 3, 4];
        byte[] second = [5, 6, 7];
        await WriteNewAsync(Path.Combine(sourcePath, "tool.exe"), first, token);
        await WriteNewAsync(
            Path.Combine(sourcePath, "nested", "deeper", "data.bin"), second, token);
        var limits = new SoftwarePreviewLimits();
        SoftwarePackagePreview source = await InspectAsync(
            sourcePath, SoftwarePackageSourceKind.Directory, token);
        var operation = CreateOperation(fixture.Path, out ManagedLease lease);
        ISoftwareStagedPackage staged = await new SoftwarePackageStager()
            .StageManagedAsync(lease, source, limits, token);
        string payloadPath = staged.PayloadPath;
        string operationRootPath = staged.OperationRoot.CanonicalPath;
        SoftwareTargetPayload expected =
            SoftwareTargetPayloadPlanner.Create(source, limits);
        try
        {
            Assert.Equal(operation.OperationId, staged.OperationId);
            Assert.Equal(operationRootPath, staged.OperationRoot.CanonicalPath);
            Assert.Equal(expected.PayloadSha256, staged.Payload.PayloadSha256);
            Assert.Equal(expected.Entries, staged.Payload.Entries);
            Assert.Contains(payloadPath, staged.KnownOwnedPaths);
            Assert.Equal(ReadIdentity(payloadPath), staged.PayloadIdentity);
            Assert.False(staged.ChildrenCleaned);
            Assert.False(staged.OperationReleased);
            Assert.Equal(ManagedWorkRootPurpose.TemporaryWork,
                lease.RequestedPurpose!.Value);
            Assert.True(Directory.Exists(Path.Combine(payloadPath, "empty")));
            await AssertCompleteTargetAsync(staged.Payload, payloadPath, limits, token);
            Assert.Equal(first, await File.ReadAllBytesAsync(
                Path.Combine(sourcePath, "tool.exe"), token));
            Assert.Equal(second, await File.ReadAllBytesAsync(
                Path.Combine(sourcePath, "nested", "deeper", "data.bin"), token));
        }
        finally
        {
            await staged.DisposeAsync();
        }

        Assert.True(staged.ChildrenCleaned);
        Assert.True(staged.OperationReleased);
        Assert.Equal(1, operation.DisposeCalls);
        Assert.False(Directory.Exists(payloadPath));
        Assert.True(Directory.Exists(operationRootPath));
        Assert.Empty(Directory.EnumerateFileSystemEntries(operationRootPath));
        Assert.True(Directory.Exists(sourcePath));
        Assert.Throws<ObjectDisposedException>(() => _ = staged.PayloadIdentity);
        Assert.Equal(first, await File.ReadAllBytesAsync(
            Path.Combine(sourcePath, "tool.exe"), token));
        Assert.Equal(second, await File.ReadAllBytesAsync(
            Path.Combine(sourcePath, "nested", "deeper", "data.bin"), token));
    }

    [Fact]
    public async Task Zip_in_data_root_is_not_rejected_only_because_its_parent_contains_work()
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("fixture.windows_identity_required");
        CancellationToken token = TestContext.Current.CancellationToken;
        using TestDirectory fixture = TestDirectory.Create();
        string archivePath = Path.Combine(fixture.Path, "software.zip");
        byte[] image = [1, 2, 3];
        byte[] data = [4, 5, 6, 7];
        await using (var stream = new FileStream(archivePath, FileMode.CreateNew,
                         FileAccess.Write, FileShare.None))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create,
                   leaveOpen: false))
        {
            archive.CreateEntry("empty/");
            ZipArchiveEntry imageEntry =
                archive.CreateEntry("assets/sample.png", CompressionLevel.NoCompression);
            await using (Stream output = imageEntry.Open())
                await output.WriteAsync(image, token);
            ZipArchiveEntry dataEntry =
                archive.CreateEntry("nested/deeper/data.bin",
                    CompressionLevel.NoCompression);
            await using (Stream output = dataEntry.Open())
                await output.WriteAsync(data, token);
        }
        byte[] archiveBefore = await File.ReadAllBytesAsync(archivePath, token);
        var limits = new SoftwarePreviewLimits();
        SoftwarePackagePreview source = await InspectAsync(
            archivePath, SoftwarePackageSourceKind.ZipArchive, token);
        var operation = CreateOperation(fixture.Path, out ManagedLease lease);
        ISoftwareStagedPackage staged = await new SoftwarePackageStager()
            .StageManagedAsync(lease, source, limits, token);
        string payloadPath = staged.PayloadPath;
        string operationRootPath = staged.OperationRoot.CanonicalPath;
        try
        {
            Assert.Equal(ReadIdentity(payloadPath), staged.PayloadIdentity);
            Assert.True(Directory.Exists(Path.Combine(payloadPath, "empty")));
            await AssertCompleteTargetAsync(staged.Payload, payloadPath, limits, token);
            Assert.Equal(image, await File.ReadAllBytesAsync(
                Path.Combine(payloadPath, "assets", "sample.png"), token));
            Assert.Equal(data, await File.ReadAllBytesAsync(
                Path.Combine(payloadPath, "nested", "deeper", "data.bin"), token));
            Assert.Equal(archiveBefore,
                await File.ReadAllBytesAsync(archivePath, token));
        }
        finally
        {
            await staged.DisposeAsync();
        }

        Assert.True(staged.ChildrenCleaned);
        Assert.True(staged.OperationReleased);
        Assert.Equal(1, operation.DisposeCalls);
        Assert.False(Directory.Exists(payloadPath));
        Assert.True(Directory.Exists(operationRootPath));
        Assert.Empty(Directory.EnumerateFileSystemEntries(operationRootPath));
        Assert.Throws<ObjectDisposedException>(() => _ = staged.PayloadIdentity);
        Assert.Equal(archiveBefore,
            await File.ReadAllBytesAsync(archivePath, token));
    }

    [Fact]
    public async Task Directory_stage_preserves_raw_ordinal_unicode_relative_paths()
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("fixture.windows_identity_required");
        CancellationToken token = TestContext.Current.CancellationToken;
        using TestDirectory fixture = TestDirectory.Create();
        string sourcePath = Directory.CreateDirectory(
            Path.Combine(fixture.Path, "source")).FullName;
        string rawLeaf = "e\u0301.bin";
        byte[] content = [1, 2, 3, 4];
        byte[] config = Encoding.UTF8.GetBytes(
            $"dependency={rawLeaf}\n");
        await WriteNewAsync(Path.Combine(sourcePath, rawLeaf), content, token);
        await WriteNewAsync(Path.Combine(sourcePath, "config.ini"), config, token);
        Assert.Contains(rawLeaf, Directory.EnumerateFiles(sourcePath)
            .Select(path => Path.GetFileName(path) ?? string.Empty));
        SoftwarePackagePreview source = await InspectAsync(
            sourcePath, SoftwarePackageSourceKind.Directory, token);
        Assert.Contains(source.Entries,
            entry => entry.RelativePath == rawLeaf);
        var operation = CreateOperation(fixture.Path, out ManagedLease lease);
        ISoftwareStagedPackage staged = await new SoftwarePackageStager()
            .StageManagedAsync(lease, source, new SoftwarePreviewLimits(), token);
        string payloadPath = staged.PayloadPath;
        string operationRootPath = staged.OperationRoot.CanonicalPath;
        string stagedPath = Path.Combine(payloadPath, rawLeaf);
        try
        {
            Assert.True(File.Exists(stagedPath));
            Assert.Equal(content, await File.ReadAllBytesAsync(stagedPath, token));
            Assert.Equal(config, await File.ReadAllBytesAsync(
                Path.Combine(payloadPath, "config.ini"), token));
            await AssertCompleteTargetAsync(
                staged.Payload, payloadPath, new SoftwarePreviewLimits(), token);
        }
        finally
        {
            await staged.DisposeAsync();
        }

        Assert.True(File.Exists(Path.Combine(sourcePath, rawLeaf)));
        Assert.Equal(content, await File.ReadAllBytesAsync(
            Path.Combine(sourcePath, rawLeaf), token));
        Assert.Equal(config, await File.ReadAllBytesAsync(
            Path.Combine(sourcePath, "config.ini"), token));
        Assert.False(Directory.Exists(payloadPath));
        Assert.True(Directory.Exists(operationRootPath));
    }

    [Fact]
    public async Task Busy_operation_retains_its_exact_handle_and_the_foreign_entry()
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("fixture.windows_identity_required");
        CancellationToken token = TestContext.Current.CancellationToken;
        using TestDirectory fixture = TestDirectory.Create();
        string sourcePath = CreateDirectorySource(fixture.Path);
        await WriteNewAsync(Path.Combine(sourcePath, "tool.exe"),
            [1, 2, 3], token);
        SoftwarePackagePreview source = await InspectAsync(
            sourcePath, SoftwarePackageSourceKind.Directory, token);
        var operation = CreateOperation(fixture.Path, out ManagedLease lease);
        string operationRootPath = operation.Root.CanonicalPath;
        string foreignPath = Path.Combine(
            operationRootPath, "foreign.bin");
        await WriteNewAsync(foreignPath, [9, 8, 7], token);

        SoftwareStagingException failure =
            await Assert.ThrowsAsync<SoftwareStagingException>(() =>
                new SoftwarePackageStager()
                    .StageManagedAsync(lease, source, new SoftwarePreviewLimits(),
                        token).AsTask());

        Assert.Equal(SoftwareStagingErrorCode.DestinationBusy, failure.Code);
        Assert.Equal(SoftwareStagingPhase.ValidateOperation, failure.Phase);
        Assert.False(failure.ChildrenCleaned);
        Assert.False(failure.OperationReleased);
        Assert.Empty(failure.KnownOwnedPaths);
        Assert.NotEmpty(failure.CleanupFailures);
        IAsyncDisposable retained = Assert.IsAssignableFrom<IAsyncDisposable>(
            failure.RetainedOperation);
        Assert.Equal(0, operation.DisposeCalls);
        Assert.Equal([9, 8, 7], await File.ReadAllBytesAsync(foreignPath, token));

        File.Delete(foreignPath);
        await retained.DisposeAsync();
        Assert.Equal(1, operation.DisposeCalls);
        Assert.True(Directory.Exists(operationRootPath));
        Assert.Empty(Directory.EnumerateFileSystemEntries(operationRootPath));
    }

    [Fact]
    public async Task Directory_change_during_copy_fails_as_source_changed_and_cleans_payload()
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("fixture.windows_identity_required");
        CancellationToken token = TestContext.Current.CancellationToken;
        using TestDirectory fixture = TestDirectory.Create();
        string sourcePath = CreateDirectorySource(fixture.Path);
        string filePath = Path.Combine(sourcePath, "tool.exe");
        await WriteNewAsync(filePath, [1, 2, 3], token);
        SoftwarePackagePreview source = await InspectAsync(
            sourcePath, SoftwarePackageSourceKind.Directory, token);
        var inspector = new FixedPreviewInspector(source);
        await RewriteWithShareNoneAsync(filePath, [1, 2, 4], token);
        var operation = CreateOperation(fixture.Path, out ManagedLease lease);

        SoftwareStagingException failure =
            await Assert.ThrowsAsync<SoftwareStagingException>(() =>
                new SoftwarePackageStager(inspector)
                    .StageManagedAsync(lease, source, new SoftwarePreviewLimits(),
                        token).AsTask());

        Assert.Equal(SoftwareStagingErrorCode.SourceChanged, failure.Code);
        Assert.Equal(SoftwareStagingPhase.CopyFiles, failure.Phase);
        Assert.True(failure.ChildrenCleaned);
        Assert.True(failure.OperationReleased);
        Assert.Empty(failure.CleanupFailures);
        Assert.Null(failure.RetainedOperation);
        Assert.NotNull(failure.PayloadPath);
        Assert.False(Directory.Exists(failure.PayloadPath));
        Assert.Equal(1, operation.DisposeCalls);
        Assert.Equal([1, 2, 4], await File.ReadAllBytesAsync(filePath, token));
    }

    [Fact]
    public async Task Release_failure_preserves_cleanup_facts_and_the_exact_retained_operation()
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("fixture.windows_identity_required");
        CancellationToken token = TestContext.Current.CancellationToken;
        using TestDirectory fixture = TestDirectory.Create();
        string sourcePath = CreateDirectorySource(fixture.Path);
        await WriteNewAsync(Path.Combine(sourcePath, "tool.exe"),
            [1, 2, 3], token);
        SoftwarePackagePreview source = await InspectAsync(
            sourcePath, SoftwarePackageSourceKind.Directory, token);
        var releaseFailure = new IOException("fixture.release_unknown");
        var operation = CreateOperation(
            fixture.Path, out ManagedLease lease, releaseFailure);
        ISoftwareStagedPackage staged = await new SoftwarePackageStager()
            .StageManagedAsync(lease, source, new SoftwarePreviewLimits(), token);
        string payloadPath = staged.PayloadPath;
        string operationRootPath = staged.OperationRoot.CanonicalPath;

        SoftwareStagingException failure =
            await Assert.ThrowsAsync<SoftwareStagingException>(() =>
                staged.DisposeAsync().AsTask());

        Assert.Equal(SoftwareStagingErrorCode.CleanupFailed, failure.Code);
        Assert.Equal(SoftwareStagingPhase.Cleanup, failure.Phase);
        Assert.True(failure.ChildrenCleaned);
        Assert.Null(failure.OperationReleased);
        Assert.Same(releaseFailure, failure.InnerException);
        Assert.Empty(failure.CleanupFailures);
        Assert.Same(staged, failure.RetainedOperation);
        Assert.False(Directory.Exists(payloadPath));
        Assert.True(Directory.Exists(operationRootPath));
        Assert.Equal(1, operation.DisposeCalls);
        Assert.Equal([1, 2, 3], await File.ReadAllBytesAsync(
            Path.Combine(sourcePath, "tool.exe"), token));
    }

    [Fact]
    public async Task Cleanup_failure_retains_the_staged_handle_and_retry_finishes_exact_remaining_cleanup()
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("fixture.windows_identity_required");
        CancellationToken token = TestContext.Current.CancellationToken;
        using TestDirectory fixture = TestDirectory.Create();
        string sourcePath = CreateDirectorySource(fixture.Path);
        await WriteNewAsync(Path.Combine(sourcePath, "a.bin"), [1, 2, 3], token);
        await WriteNewAsync(Path.Combine(sourcePath, "z.bin"), [4, 5, 6], token);
        SoftwarePackagePreview source = await InspectAsync(
            sourcePath, SoftwarePackageSourceKind.Directory, token);
        var operation = CreateOperation(fixture.Path, out ManagedLease lease);
        var deleteFailure = new IOException("fixture.one_shot_delete_failure");
        int deleteAttempts = 0;
        int injectedFailures = 0;
        var stager = new SoftwarePackageStager
        {
            DeleteFaultForFixture = _ =>
            {
                if (Interlocked.Increment(ref deleteAttempts) != 2)
                    return null;
                Interlocked.Increment(ref injectedFailures);
                return deleteFailure;
            }
        };
        ISoftwareStagedPackage staged = await stager
            .StageManagedAsync(lease, source, new SoftwarePreviewLimits(), token);
        string payloadPath = staged.PayloadPath;
        string operationRootPath = staged.OperationRoot.CanonicalPath;
        string deletedPath = Path.Combine(payloadPath, "a.bin");
        string remainingPath = Path.Combine(payloadPath, "z.bin");

        SoftwareStagingException failure =
            await Assert.ThrowsAsync<SoftwareStagingException>(() =>
                staged.DisposeAsync().AsTask());

        Assert.Equal(SoftwareStagingErrorCode.CleanupFailed, failure.Code);
        Assert.False(failure.ChildrenCleaned);
        Assert.False(failure.OperationReleased);
        Assert.Same(staged, failure.RetainedOperation);
        Assert.False(File.Exists(deletedPath));
        Assert.True(File.Exists(remainingPath));
        Assert.Equal(1, injectedFailures);
        Assert.Equal(0, operation.DisposeCalls);

        await RewriteWithShareNoneAsync(remainingPath, [9, 9, 9], token);
        SoftwareStagingException changedRemainder =
            await Assert.ThrowsAsync<SoftwareStagingException>(() =>
                staged.DisposeAsync().AsTask());
        Assert.Equal(SoftwareStagingErrorCode.CleanupFailed,
            changedRemainder.Code);
        Assert.Same(staged, changedRemainder.RetainedOperation);
        Assert.True(File.Exists(remainingPath));
        Assert.Equal(0, operation.DisposeCalls);
        await RewriteWithShareNoneAsync(remainingPath, [4, 5, 6], token);

        string foreignPath = Path.Combine(payloadPath, "foreign.bin");
        await WriteNewAsync(foreignPath, [9], token);
        SoftwareStagingException unexpectedMember =
            await Assert.ThrowsAsync<SoftwareStagingException>(() =>
                staged.DisposeAsync().AsTask());
        Assert.Equal(SoftwareStagingErrorCode.CleanupFailed,
            unexpectedMember.Code);
        Assert.Same(staged, unexpectedMember.RetainedOperation);
        Assert.True(File.Exists(foreignPath));
        Assert.True(File.Exists(remainingPath));
        Assert.Equal(0, operation.DisposeCalls);
        File.Delete(foreignPath);

        await staged.DisposeAsync();
        Assert.True(staged.ChildrenCleaned);
        Assert.True(staged.OperationReleased);
        Assert.Equal(1, operation.DisposeCalls);
        Assert.False(Directory.Exists(payloadPath));
        Assert.True(Directory.Exists(operationRootPath));
        Assert.Empty(Directory.EnumerateFileSystemEntries(operationRootPath));
        Assert.Equal([1, 2, 3], await File.ReadAllBytesAsync(
            Path.Combine(sourcePath, "a.bin"), token));
        Assert.Equal([4, 5, 6], await File.ReadAllBytesAsync(
            Path.Combine(sourcePath, "z.bin"), token));
    }

    [Fact]
    public async Task Copy_body_and_target_close_failures_are_both_preserved_after_real_close()
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("fixture.windows_identity_required");
        CancellationToken token = TestContext.Current.CancellationToken;
        using TestDirectory fixture = TestDirectory.Create();
        string sourcePath = CreateDirectorySource(fixture.Path);
        await WriteNewAsync(Path.Combine(sourcePath, "tool.exe"),
            [1, 2, 3], token);
        SoftwarePackagePreview source = await InspectAsync(
            sourcePath, SoftwarePackageSourceKind.Directory, token);
        var operation = CreateOperation(fixture.Path, out ManagedLease lease);
        var bodyFailure = new SoftwareStagingException(
            SoftwareStagingErrorCode.SourceChanged,
            SoftwareStagingPhase.CopyFiles);
        var closeFailure = new IOException("fixture.target_close_failure");
        int closeFaults = 0;
        var stager = new SoftwarePackageStager
        {
            CopyFaultForFixture = _ => bodyFailure,
            PendingCloseFactoryForFixture = (label, closer, verifier) =>
                new SoftwarePendingClose(label, async () =>
                {
                    await closer();
                    if (label == "software.stage.target-output"
                        && Interlocked.Increment(ref closeFaults) == 1)
                        throw closeFailure;
                }, faultForFixture: null, isClosed: verifier)
        };

        SoftwareStagingException failure =
            await Assert.ThrowsAsync<SoftwareStagingException>(() =>
                stager.StageManagedAsync(
                    lease, source, new SoftwarePreviewLimits(), token).AsTask());

        Assert.Equal(SoftwareStagingErrorCode.SourceChanged, failure.Code);
        Assert.Same(bodyFailure, failure.InnerException);
        IEnumerable<Exception> attached =
            Assert.IsAssignableFrom<IEnumerable<Exception>>(
                bodyFailure.Data["software.staging.close_failures"]);
        Assert.Same(closeFailure, Assert.Single(attached));
        Assert.Same(closeFailure, Assert.Single(failure.CleanupFailures));
        Assert.True(failure.ChildrenCleaned);
        Assert.True(failure.OperationReleased);
        Assert.Null(failure.RetainedOperation);
        Assert.Equal(1, operation.DisposeCalls);
    }

    [Fact]
    public async Task Zip_entry_close_failure_without_verifier_stays_unknown_and_retains_operation()
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("fixture.windows_identity_required");
        CancellationToken token = TestContext.Current.CancellationToken;
        await using var fixture = new UnknownStagingFixture();
        string archivePath = Path.Combine(fixture.Path, "software.zip");
        await using (var stream = new FileStream(archivePath, FileMode.CreateNew,
                         FileAccess.Write, FileShare.None))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create,
                   leaveOpen: false))
        {
            byte[] entryBytes = [1, 2, 3];
            ZipArchiveEntry entry = archive.CreateEntry(
                "tool.exe", CompressionLevel.NoCompression);
            await using Stream output = entry.Open();
            await output.WriteAsync(entryBytes, token);
        }
        SoftwarePackagePreview source = await InspectAsync(
            archivePath, SoftwarePackageSourceKind.ZipArchive, token);
        var operation = CreateOperation(fixture.Path, out ManagedLease lease);
        var bodyFailure = new SoftwareStagingException(
            SoftwareStagingErrorCode.SourceChanged,
            SoftwareStagingPhase.CopyFiles);
        var closeFailure = new IOException("fixture.zip_entry_close_failure");
        int closeFaults = 0;
        var stager = new SoftwarePackageStager(probe: fixture)
        {
            CopyFaultForFixture = _ => bodyFailure,
            PendingCloseFactoryForFixture = (label, closer, verifier) =>
            {
                var pending = fixture.TrackPendingClose(label, closer, async () =>
                {
                    await closer();
                    if (label == "software.stage.zip-entry"
                        && Interlocked.Increment(ref closeFaults) == 1)
                        throw closeFailure;
                }, verifier);
                return pending;
            }
        };

        SoftwareStagingException failure =
            await Assert.ThrowsAsync<SoftwareStagingException>(() =>
                stager.StageManagedAsync(
                    lease, source, new SoftwarePreviewLimits(), token).AsTask());

        Assert.Equal(SoftwareStagingErrorCode.SourceChanged, failure.Code);
        Assert.Same(bodyFailure, failure.InnerException);
        Assert.Contains(failure.CleanupFailures,
            item => ReferenceEquals(item, closeFailure));
        Assert.Contains(failure.CleanupFailures,
            item => item is IOException
                && item.Message == "software.staging.close_unknown");
        Assert.Contains(fixture.PendingCloses,
            item => item.Label == "software.stage.zip-archive"
                && !item.Closed && !item.HadFailure);
        Assert.Contains(fixture.PendingCloses,
            item => item.Label == "software.stage.zip-input"
                && !item.Closed && !item.HadFailure);
        Assert.False(failure.ChildrenCleaned);
        Assert.False(failure.OperationReleased);
        IAsyncDisposable retained = Assert.IsAssignableFrom<IAsyncDisposable>(
            failure.RetainedOperation);
        Assert.Equal(0, operation.DisposeCalls);

        SoftwareStagingException retry =
            await Assert.ThrowsAsync<SoftwareStagingException>(() =>
                retained.DisposeAsync().AsTask());
        Assert.Equal(SoftwareStagingErrorCode.CleanupFailed, retry.Code);
        Assert.Same(retained, retry.RetainedOperation);
        Assert.Equal(0, operation.DisposeCalls);
    }

    [Fact]
    public async Task Nested_zip_close_failures_are_merged_without_losing_the_body_primary()
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("fixture.windows_identity_required");
        CancellationToken token = TestContext.Current.CancellationToken;
        await using var fixture = new UnknownStagingFixture();
        string archivePath = Path.Combine(fixture.Path, "software.zip");
        await using (var stream = new FileStream(archivePath, FileMode.CreateNew,
                         FileAccess.Write, FileShare.None))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create,
                   leaveOpen: false))
        {
            byte[] entryBytes = [1, 2, 3];
            ZipArchiveEntry entry = archive.CreateEntry(
                "tool.exe", CompressionLevel.NoCompression);
            await using Stream output = entry.Open();
            await output.WriteAsync(entryBytes, token);
        }
        SoftwarePackagePreview source = await InspectAsync(
            archivePath, SoftwarePackageSourceKind.ZipArchive, token);
        var operation = CreateOperation(fixture.Path, out ManagedLease lease);
        var bodyFailure = new SoftwareStagingException(
            SoftwareStagingErrorCode.SourceChanged,
            SoftwareStagingPhase.CopyFiles);
        var outputClose = new IOException("fixture.output_close");
        var archiveClose = new IOException("fixture.archive_close");
        var expectedByLabel = new Dictionary<string, Exception>
        {
            ["software.stage.target-output"] = outputClose,
            ["software.stage.zip-archive"] = archiveClose
        };
        var callsByLabel = new Dictionary<string, int>();
        var gate = new object();
        var stager = new SoftwarePackageStager(probe: fixture)
        {
            CopyFaultForFixture = _ => bodyFailure,
            PendingCloseFactoryForFixture = (label, closer, verifier) =>
            {
                var pending = fixture.TrackPendingClose(label, closer, async () =>
                {
                    await closer();
                    if (!expectedByLabel.TryGetValue(
                            label, out Exception? failure))
                        return;
                    lock (gate)
                    {
                        callsByLabel.TryGetValue(label, out int calls);
                        callsByLabel[label] = ++calls;
                        if (calls == 1) throw failure;
                    }
                }, verifier);
                return pending;
            }
        };

        SoftwareStagingException failure =
            await Assert.ThrowsAsync<SoftwareStagingException>(() =>
                stager.StageManagedAsync(
                    lease, source, new SoftwarePreviewLimits(), token).AsTask());

        Assert.Equal(SoftwareStagingErrorCode.SourceChanged, failure.Code);
        Assert.Same(bodyFailure, failure.InnerException);
        IEnumerable<Exception> attached =
            Assert.IsAssignableFrom<IEnumerable<Exception>>(
                bodyFailure.Data["software.staging.close_failures"]);
        Exception[] attachedValues = attached.ToArray();
        Assert.Contains(attachedValues, item => ReferenceEquals(item, outputClose));
        Assert.Contains(attachedValues, item => ReferenceEquals(item, archiveClose));
        Assert.Contains(failure.CleanupFailures,
            item => ReferenceEquals(item, outputClose));
        Assert.Contains(failure.CleanupFailures,
            item => ReferenceEquals(item, archiveClose));
        Assert.Contains(fixture.PendingCloses,
            item => item.Label == "software.stage.zip-input"
                && !item.Closed && !item.HadFailure);
        Assert.False(failure.ChildrenCleaned);
        Assert.False(failure.OperationReleased);
        IAsyncDisposable retained = Assert.IsAssignableFrom<IAsyncDisposable>(
            failure.RetainedOperation);
        Assert.Equal(0, operation.DisposeCalls);
        Assert.Same(retained, failure.RetainedOperation);
    }

    [Fact]
    public async Task Source_guard_close_unknown_retains_the_same_staged_chain()
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("fixture.windows_identity_required");
        CancellationToken token = TestContext.Current.CancellationToken;
        await using var fixture = new UnknownStagingFixture();
        string sourcePath = CreateDirectorySource(fixture.Path);
        await WriteNewAsync(Path.Combine(sourcePath, "tool.exe"),
            [1, 2, 3], token);
        SoftwarePackagePreview source = await InspectAsync(
            sourcePath, SoftwarePackageSourceKind.Directory, token);
        var operation = CreateOperation(fixture.Path, out ManagedLease lease);
        fixture.FailFirstSelectedPath = sourcePath;
        var stager = new SoftwarePackageStager(probe: fixture);

        SoftwareStagingException failure =
            await Assert.ThrowsAsync<SoftwareStagingException>(() =>
                stager.StageManagedAsync(
                    lease, source, new SoftwarePreviewLimits(), token).AsTask());

        Assert.Equal(SoftwareStagingErrorCode.CleanupFailed, failure.Code);
        Assert.NotNull(fixture.SelectedHandle);
        Assert.Equal(2, fixture.SelectedHandle.DisposeAttempts);
        Assert.False(failure.ChildrenCleaned);
        Assert.False(failure.OperationReleased);
        IAsyncDisposable retained = Assert.IsAssignableFrom<IAsyncDisposable>(
            failure.RetainedOperation);
        Assert.Equal(0, operation.DisposeCalls);
        Assert.NotNull(failure.PayloadPath);
        Assert.True(Directory.Exists(failure.PayloadPath));

        SoftwareStagingException retry =
            await Assert.ThrowsAsync<SoftwareStagingException>(() =>
                retained.DisposeAsync().AsTask());
        Assert.Equal(SoftwareStagingErrorCode.CleanupFailed, retry.Code);
        Assert.Equal(3, fixture.SelectedHandle.DisposeAttempts);
        Assert.Same(retained, retry.RetainedOperation);
        Assert.Equal(0, operation.DisposeCalls);
    }

    [Fact]
    public async Task Payload_guard_close_unknown_stays_same_staged_and_never_releases_operation()
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("fixture.windows_identity_required");
        CancellationToken token = TestContext.Current.CancellationToken;
        await using var fixture = new UnknownStagingFixture();
        string sourcePath = CreateDirectorySource(fixture.Path);
        await WriteNewAsync(Path.Combine(sourcePath, "tool.exe"),
            [1, 2, 3], token);
        SoftwarePackagePreview source = await InspectAsync(
            sourcePath, SoftwarePackageSourceKind.Directory, token);
        var operation = CreateOperation(fixture.Path, out ManagedLease lease);
        string payloadPath = Path.Combine(
            operation.Root.CanonicalPath, "payload");
        fixture.FailFirstSelectedPath = payloadPath;
        var stager = new SoftwarePackageStager(probe: fixture);
        ISoftwareStagedPackage staged = await stager.StageManagedAsync(
            lease, source, new SoftwarePreviewLimits(), token);
        string stagedPayloadPath = staged.PayloadPath;

        SoftwareStagingException failure =
            await Assert.ThrowsAsync<SoftwareStagingException>(() =>
                staged.DisposeAsync().AsTask());

        Assert.Equal(SoftwareStagingErrorCode.CleanupFailed, failure.Code);
        Assert.NotNull(fixture.SelectedHandle);
        Assert.Equal(1, fixture.SelectedHandle.DisposeAttempts);
        Assert.False(failure.ChildrenCleaned);
        Assert.False(failure.OperationReleased);
        Assert.Same(staged, failure.RetainedOperation);
        Assert.True(Directory.Exists(stagedPayloadPath));
        Assert.Equal(0, operation.DisposeCalls);

        SoftwareStagedPackage concrete =
            Assert.IsType<SoftwareStagedPackage>(staged);
        bool callbackInvoked = false;
        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            concrete.RunWithOperationAsync<Guid>(
                (_, _) =>
                {
                    callbackInvoked = true;
                    return ValueTask.FromResult(Guid.Empty);
                },
                token).AsTask());
        Assert.False(callbackInvoked);
        Assert.Equal(0, operation.DisposeCalls);

        SoftwareStagingException retry =
            await Assert.ThrowsAsync<SoftwareStagingException>(() =>
                staged.DisposeAsync().AsTask());
        Assert.Equal(SoftwareStagingErrorCode.CleanupFailed, retry.Code);
        Assert.Equal(2, fixture.SelectedHandle.DisposeAttempts);
        Assert.Same(staged, retry.RetainedOperation);
        Assert.Equal(0, operation.DisposeCalls);
    }

    [Fact]
    public async Task Operation_callback_receives_the_same_live_operation_and_blocks_dispose()
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("fixture.windows_identity_required");
        CancellationToken token = TestContext.Current.CancellationToken;
        using TestDirectory fixture = TestDirectory.Create();
        string sourcePath = CreateDirectorySource(fixture.Path);
        await WriteNewAsync(Path.Combine(sourcePath, "tool.exe"),
            [1, 2, 3], token);
        SoftwarePackagePreview source = await InspectAsync(
            sourcePath, SoftwarePackageSourceKind.Directory, token);
        var operation = CreateOperation(fixture.Path, out ManagedLease lease);
        ISoftwareStagedPackage staged = await new SoftwarePackageStager()
            .StageManagedAsync(lease, source, new SoftwarePreviewLimits(), token);
        SoftwareStagedPackage concrete =
            Assert.IsType<SoftwareStagedPackage>(staged);
        string payloadPath = staged.PayloadPath;
        var entered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        Task<Guid> scoped = concrete.RunWithOperationAsync(async (actual, ct) =>
        {
            Assert.Same(operation, actual);
            entered.SetResult();
            await release.Task.WaitAsync(ct);
            return actual.OperationId;
        }, token).AsTask();
        await entered.Task.WaitAsync(token);

        Task dispose = staged.DisposeAsync().AsTask();
        try
        {
            Assert.False(dispose.IsCompleted);
            Assert.Equal(0, operation.DisposeCalls);
        }
        finally
        {
            release.TrySetResult();
        }

        Assert.Equal(operation.OperationId, await scoped);
        await dispose;
        Assert.Equal(1, operation.DisposeCalls);
        Assert.True(staged.ChildrenCleaned);
        Assert.True(staged.OperationReleased);
        Assert.False(Directory.Exists(payloadPath));
    }

    [Fact]
    public async Task Operation_callback_failure_propagates_and_releases_the_close_gate()
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("fixture.windows_identity_required");
        CancellationToken token = TestContext.Current.CancellationToken;
        using TestDirectory fixture = TestDirectory.Create();
        string sourcePath = CreateDirectorySource(fixture.Path);
        await WriteNewAsync(Path.Combine(sourcePath, "tool.exe"),
            [1, 2, 3], token);
        SoftwarePackagePreview source = await InspectAsync(
            sourcePath, SoftwarePackageSourceKind.Directory, token);
        var operation = CreateOperation(fixture.Path, out ManagedLease lease);
        ISoftwareStagedPackage staged = await new SoftwarePackageStager()
            .StageManagedAsync(lease, source, new SoftwarePreviewLimits(), token);
        SoftwareStagedPackage concrete =
            Assert.IsType<SoftwareStagedPackage>(staged);
        var callbackFailure = new InvalidOperationException(
            "fixture.operation_callback_failure");

        InvalidOperationException failure =
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                concrete.RunWithOperationAsync<Guid>(
                    (_, _) => ValueTask.FromException<Guid>(callbackFailure),
                    token).AsTask());

        Assert.Same(callbackFailure, failure);
        Assert.Equal(0, operation.DisposeCalls);
        await staged.DisposeAsync();
        Assert.Equal(1, operation.DisposeCalls);
        Assert.True(staged.ChildrenCleaned);
        Assert.True(staged.OperationReleased);
    }

    private static string CreateDirectorySource(string dataRoot)
    {
        string source = Directory.CreateDirectory(
            Path.Combine(dataRoot, "source")).FullName;
        Directory.CreateDirectory(Path.Combine(source, "empty"));
        Directory.CreateDirectory(Path.Combine(source, "nested", "deeper"));
        return source;
    }

    private static SuppliedOperation CreateOperation(
        string dataRoot,
        out ManagedLease lease,
        Exception? releaseFailure = null)
    {
        string workParent = Directory.CreateDirectory(Path.Combine(
            dataRoot, SpaceDescriptorContract.WorkDirectory)).FullName;
        Guid operationId = Guid.NewGuid();
        string operationRoot = Directory.CreateDirectory(Path.Combine(
            workParent, ".tracefold-work-" + operationId.ToString("N"))).FullName;
        var operation = new SuppliedOperation(
            operationId,
            ManagedWorkRootPurpose.TemporaryWork,
            ResolveSnapshot(operationRoot),
            releaseFailure);
        lease = new ManagedLease(ResolveSnapshot(dataRoot), operation);
        return operation;
    }

    private static ManagedLease CreateLease(string dataRoot) =>
        new(ResolveSnapshot(dataRoot), operation: null);

    private static RootIdentitySnapshot ResolveSnapshot(string path)
    {
        using RootIdentityProbeResult result =
            new Win32RootIdentityResolver().Probe(path);
        if (result.State != RootIdentityProbeState.VerifiedExistingDirectory
            || result.Handle is null)
            throw new IOException("fixture.physical_identity_required");
        return result.Handle.Snapshot;
    }

    private static RootIdentity ReadIdentity(string path)
    {
        using RootIdentityProbeResult result =
            new Win32RootIdentityResolver().Probe(path);
        if (result.State != RootIdentityProbeState.VerifiedExistingDirectory
            || result.Handle is null)
            throw new IOException("fixture.payload_identity_required");
        return result.Handle.Snapshot.Identity;
    }

    private static async Task<SoftwarePackagePreview> InspectAsync(
        string path,
        SoftwarePackageSourceKind kind,
        CancellationToken cancellationToken) =>
        await new SoftwarePackageInspector().InspectAsync(
            new SoftwarePreviewRequest(path, kind), cancellationToken);

    private static async Task AssertCompleteTargetAsync(
        SoftwareTargetPayload payload,
        string payloadPath,
        SoftwarePreviewLimits limits,
        CancellationToken cancellationToken)
    {
        SoftwarePackagePreview target = await new SoftwarePackageInspector()
            .InspectAsync(
                new SoftwarePreviewRequest(
                    payloadPath, SoftwarePackageSourceKind.Directory)
                {
                    Limits = limits
                },
                cancellationToken);
        Assert.True(payload.MatchesCompleteDirectory(target));
    }

    private static async Task WriteNewAsync(
        string path, byte[] content, CancellationToken cancellationToken)
    {
        await using var output = new FileStream(path, FileMode.CreateNew,
            FileAccess.Write, FileShare.None, 81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        await output.WriteAsync(content, cancellationToken);
        await output.FlushAsync(cancellationToken);
    }

    private static async Task RewriteWithShareNoneAsync(
        string path, byte[] content, CancellationToken cancellationToken)
    {
        await using var output = new FileStream(path, FileMode.Create,
            FileAccess.Write, FileShare.None, 81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        await output.WriteAsync(content, cancellationToken);
        await output.FlushAsync(cancellationToken);
    }

    private static SoftwarePackagePreview EmptyDirectoryPreview(string leaf) =>
        new(
            SoftwarePackageSourceKind.Directory,
            Path.GetFullPath(Path.Combine(Path.GetTempPath(), leaf)),
            null,
            null,
            [],
            totalFileBytes: 0,
            totalCompressedBytes: 0,
            inventorySha256: new string('A', 64));

    private sealed class UnknownStagingFixture
        : IRootIdentityProbe, IAsyncDisposable
    {
        private TestDirectory? _directory = TestDirectory.Create();
        private readonly Win32RootIdentityResolver _resolver = new();
        private readonly List<IRootIdentityHandle> _handles = [];
        private readonly List<SoftwarePendingClose> _pendingCloses = [];
        private readonly List<(string Label, Func<ValueTask> Close)> _actualCloses = [];
        private bool _disposed;

        public string Path => _directory?.Path
            ?? throw new ObjectDisposedException(nameof(UnknownStagingFixture));
        public string? FailFirstSelectedPath { get; set; }
        public OneShotCloseHandle? SelectedHandle { get; private set; }
        public IReadOnlyList<SoftwarePendingClose> PendingCloses =>
            Array.AsReadOnly(_pendingCloses.ToArray());

        public RootIdentityProbeResult Probe(string directoryPath)
        {
            RootIdentityProbeResult actual = _resolver.Probe(directoryPath);
            if (actual.Handle is null)
                return actual;
            RootIdentitySnapshot snapshot = actual.Handle.Snapshot;
            IRootIdentityHandle tracked;
            if (FailFirstSelectedPath is not null
                && StringComparer.OrdinalIgnoreCase.Equals(
                    System.IO.Path.GetFullPath(directoryPath),
                    System.IO.Path.GetFullPath(FailFirstSelectedPath)))
            {
                SelectedHandle = new OneShotCloseHandle(snapshot);
                tracked = SelectedHandle;
                actual.Dispose();
            }
            else
            {
                tracked = new TrackingHandle(actual.Handle, snapshot);
            }
            _handles.Add(tracked);
            return new RootIdentityProbeResult(tracked);
        }

        public SoftwarePendingClose TrackPendingClose(
            string label,
            Func<ValueTask> actualClose,
            Func<ValueTask> effectiveClose,
            Func<bool>? isClosed)
        {
            var pending = new SoftwarePendingClose(
                label, effectiveClose, faultForFixture: null,
                isClosed: isClosed);
            _actualCloses.Add((label, actualClose));
            _pendingCloses.Add(pending);
            return pending;
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _disposed = true;
            var failures = new List<Exception>();
            foreach ((_, Func<ValueTask> close) in _actualCloses
                         .OrderBy(item => ClosePriority(item.Label)))
            {
                try { await close(); }
                catch (Exception failure)
                {
                    failures.Add(failure);
                    break;
                }
            }
            if (failures.Count == 0)
            {
                for (int index = _handles.Count - 1; index >= 0; index--)
                {
                    try { _handles[index].Dispose(); }
                    catch (Exception failure) { failures.Add(failure); }
                }
            }
            if (failures.Count != 0)
            {
                var failure = new AggregateException(
                    "fixture.owned_cleanup_failed", failures);
                failure.Data["fixture.ownedRoot"] = Path;
                throw failure;
            }
            _directory?.Dispose();
            _directory = null;
        }

        private static int ClosePriority(string label) => label switch
        {
            "software.stage.target-output" => 0,
            "software.stage.zip-entry" => 1,
            "software.stage.zip-archive" => 2,
            "software.stage.source-input" => 3,
            "software.stage.zip-input" => 4,
            _ => 5
        };
    }

    private sealed class OneShotCloseHandle(RootIdentitySnapshot snapshot)
        : IRootIdentityHandle
    {
        private int _disposeAttempts;

        public RootIdentitySnapshot Snapshot { get; } = snapshot;
        public int DisposeAttempts => Volatile.Read(ref _disposeAttempts);

        public void Dispose()
        {
            int attempt = Interlocked.Increment(ref _disposeAttempts);
            if (attempt == 1)
                throw new IOException("fixture.guard_close_failure");
            Closed = true;
        }

        public bool Closed { get; private set; }
    }

    private sealed class TrackingHandle(
        IRootIdentityHandle inner,
        RootIdentitySnapshot snapshot) : IRootIdentityHandle
    {
        public RootIdentitySnapshot Snapshot { get; } = snapshot;

        public void Dispose()
        {
            inner.Dispose();
        }
    }

    private sealed class FixedPreviewInspector(SoftwarePackagePreview preview)
        : ISoftwarePackageInspector
    {
        public SoftwarePackagePreview Preview { get; } = preview;
        public int InspectCalls { get; private set; }

        public Task<SoftwarePackagePreview> InspectAsync(
            SoftwarePreviewRequest request,
            CancellationToken cancellationToken)
        {
            InspectCalls++;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Preview);
        }
    }

    private sealed class LeaseWithoutOperations : IRootClaimLease
    {
        public SpaceContext Context =>
            throw new InvalidOperationException("fixture.context_must_not_be_read");
        public RootClaimLeaseReference Reference =>
            throw new InvalidOperationException("fixture.reference_must_not_be_read");
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class ManagedLease : IRootClaimLease, IManagedSpaceOperations
    {
        private readonly SuppliedOperation? _operation;

        public ManagedLease(
            RootIdentitySnapshot dataRoot,
            SuppliedOperation? operation)
        {
            _operation = operation;
            var descriptor = new SpaceDescriptor(
                new SpaceId(Guid.NewGuid()), "Software staging test");
            Context = new SpaceContext(
                descriptor, dataRoot, new string('B', 64));
            Reference = new RootClaimLeaseReference(
                Guid.NewGuid(), Guid.NewGuid(), descriptor.SpaceId,
                dataRoot.Identity);
        }

        public SpaceContext Context { get; }
        public RootClaimLeaseReference Reference { get; }
        public int WorkRootCalls { get; private set; }
        public ManagedWorkRootPurpose? RequestedPurpose { get; private set; }

        public ValueTask<IManagedSpaceOperation> CreateOwnedWorkRootAsync(
            ManagedWorkRootPurpose purpose,
            CancellationToken cancellationToken)
        {
            WorkRootCalls++;
            RequestedPurpose = purpose;
            cancellationToken.ThrowIfCancellationRequested();
            return _operation is null
                ? ValueTask.FromException<IManagedSpaceOperation>(
                    new InvalidOperationException("fixture.work_root_not_supplied"))
                : ValueTask.FromResult<IManagedSpaceOperation>(_operation);
        }

        public ValueTask<IManagedSpaceOperation> CreateOwnedBackupRootAsync(
            string existingDestinationParent,
            CancellationToken cancellationToken) =>
            ValueTask.FromException<IManagedSpaceOperation>(
                new InvalidOperationException("fixture.unexpected_backup"));

        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class SuppliedOperation(
        Guid operationId,
        ManagedWorkRootPurpose purpose,
        RootIdentitySnapshot root,
        Exception? releaseFailure) : IManagedSpaceOperation
    {
        public Guid OperationId { get; } = operationId;
        public ManagedWorkRootPurpose Purpose { get; } = purpose;
        public RootIdentitySnapshot Root => DisposeCalls == 0
            ? root
            : throw new ObjectDisposedException(nameof(SuppliedOperation));
        public int DisposeCalls { get; private set; }

        public void Dispose()
        {
            DisposeCalls++;
            if (releaseFailure is not null)
                throw releaseFailure;
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
