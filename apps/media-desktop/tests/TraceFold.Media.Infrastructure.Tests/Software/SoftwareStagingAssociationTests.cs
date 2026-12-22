using System.Runtime.ExceptionServices;
using TraceFold.Media.Application.Software;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Software;
using TraceFold.Media.Infrastructure.Spaces;
using TraceFold.Media.Infrastructure.Tests.Support;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Software;

[Trait("Effects", "OwnedSoftwareManagedStagingAssociation")]
public sealed class SoftwareStagingAssociationTests
{
    [Fact]
    public async Task Association_observes_empty_payload_before_copy_and_then_stage_proceeds()
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("fixture.windows_identity_required");
        CancellationToken token = TestContext.Current.CancellationToken;
        using TestDirectory fixture = TestDirectory.Create();
        string sourcePath = await CreateSourceAsync(fixture.Path, token);
        SoftwarePackagePreview source = await InspectSourceAsync(sourcePath, token);
        var operation = CreateOperation(fixture.Path, out ManagedLease lease);
        SoftwareStagingAssociation? observed = null;
        int copyHookCalls = 0;
        var entered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var stager = new SoftwarePackageStager
        {
            CopyFaultForFixture = _ =>
            {
                copyHookCalls++;
                return null;
            }
        };
        Task<ISoftwareStagedPackage> staging = stager.StageManagedAsync(
                lease,
                source,
                new SoftwarePreviewLimits(),
                async (association, callbackToken) =>
                {
                    observed = association;
                    Assert.Equal(operation.OperationId, association.OperationId);
                    Assert.Equal(operation.Root.Identity,
                        association.OperationRoot.Identity);
                    Assert.Equal(operation.Root.CanonicalPath,
                        association.OperationRoot.CanonicalPath);
                    Assert.Equal(source.SourceFullPath,
                        association.Source.SourceFullPath);
                    Assert.Equal(source.InventorySha256,
                        association.Source.InventorySha256);
                    Assert.Equal(
                        ResolveSnapshot(association.PayloadPath).Identity,
                        association.PayloadIdentity);
                    Assert.Equal(
                        SoftwareTargetPayloadPlanner.Create(
                            source, new SoftwarePreviewLimits()).PayloadSha256,
                        association.Payload.PayloadSha256);
                    Assert.True(Directory.Exists(association.PayloadPath));
                    Assert.Empty(Directory.EnumerateFileSystemEntries(
                        association.PayloadPath));
                    entered.TrySetResult();
                    await release.Task.WaitAsync(callbackToken);
                },
                token).AsTask();
        Task first = await Task.WhenAny(entered.Task, staging);
        if (ReferenceEquals(first, staging))
        {
            if (staging.IsFaulted || staging.IsCanceled)
                await staging;
            ISoftwareStagedPackage unexpected = await staging;
            await unexpected.DisposeAsync();
            Assert.Fail("association callback did not pause before copy");
        }
        ISoftwareStagedPackage? staged = null;
        try
        {
            await entered.Task.WaitAsync(token);
            Assert.NotNull(observed);
            Assert.False(staging.IsCompleted);
            Assert.Equal(0, copyHookCalls);
            Assert.Empty(Directory.EnumerateFileSystemEntries(
                observed.PayloadPath));
            release.TrySetResult();
            staged = await staging;
            Assert.Equal(staged.OperationId, observed.OperationId);
            Assert.Equal(staged.PayloadPath, observed.PayloadPath);
            Assert.Equal(staged.Payload.PayloadSha256,
                observed.Payload.PayloadSha256);
            Assert.Equal(1, copyHookCalls);
            Assert.Equal([1, 2, 3], await File.ReadAllBytesAsync(
                Path.Combine(staged.PayloadPath, "tool.exe"), token));
            Assert.True(Directory.Exists(
                Path.Combine(staged.PayloadPath, "empty")));
            Assert.True(Directory.Exists(
                Path.Combine(staged.PayloadPath, "nested", "deeper")));
            Assert.Equal([1, 2, 3], await File.ReadAllBytesAsync(
                Path.Combine(sourcePath, "tool.exe"), token));
        }
        finally
        {
            release.TrySetResult();
            if (staged is not null)
            {
                await staged.DisposeAsync();
            }
            else
            {
                Exception? joinFailure = null;
                ISoftwareStagedPackage? unexpected = null;
                try
                {
                    unexpected = await staging;
                }
                catch (Exception failure)
                {
                    joinFailure = failure;
                }
                if (unexpected is not null)
                {
                    await unexpected.DisposeAsync();
                }
                if (joinFailure is not null)
                    ExceptionDispatchInfo.Capture(joinFailure).Throw();
            }
        }
        Assert.Equal(1, operation.DisposeCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Association_failure_or_cancellation_stops_before_every_copy(
        bool cancel)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("fixture.windows_identity_required");
        CancellationToken token = TestContext.Current.CancellationToken;
        using TestDirectory fixture = TestDirectory.Create();
        string sourcePath = await CreateSourceAsync(fixture.Path, token);
        byte[] sourceBytes = await File.ReadAllBytesAsync(
            Path.Combine(sourcePath, "tool.exe"), token);
        SoftwarePackagePreview source = await InspectSourceAsync(sourcePath, token);
        var operation = CreateOperation(fixture.Path, out ManagedLease lease);
        var callbackFailure = new IOException("fixture.association_failure");
        string? payloadPath = null;
        int copyHookCalls = 0;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var stager = new SoftwarePackageStager
        {
            CopyFaultForFixture = _ =>
            {
                copyHookCalls++;
                return null;
            }
        };
        ISoftwareStagedPackage? unexpected = null;

        async Task Invoke()
        {
            unexpected = await stager.StageManagedAsync(
                lease,
                source,
                new SoftwarePreviewLimits(),
                async (association, callbackToken) =>
                {
                    payloadPath = association.PayloadPath;
                    Assert.Empty(Directory.EnumerateFileSystemEntries(payloadPath));
                    if (cancel)
                    {
                        await Task.Yield();
                        cancellation.Cancel();
                        callbackToken.ThrowIfCancellationRequested();
                    }
                    await Task.Yield();
                    throw callbackFailure;
                },
                cancellation.Token);
        }

        try
        {
            if (cancel)
            {
                OperationCanceledException canceled =
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(Invoke);
                Assert.Equal(cancellation.Token, canceled.CancellationToken);
            }
            else
            {
                SoftwareStagingException failure =
                    await Assert.ThrowsAsync<SoftwareStagingException>(Invoke);
                Assert.Equal(SoftwareStagingErrorCode.CopyFailed, failure.Code);
                Assert.Equal(SoftwareStagingPhase.AssociateStaging, failure.Phase);
                Assert.Same(callbackFailure, failure.InnerException);
                Assert.True(failure.ChildrenCleaned);
                Assert.True(failure.OperationReleased);
                Assert.Null(failure.RetainedOperation);
            }
        }
        finally
        {
            if (unexpected is not null)
                await unexpected.DisposeAsync();
        }

        Assert.Equal(0, copyHookCalls);
        Assert.NotNull(payloadPath);
        Assert.False(Directory.Exists(payloadPath));
        Assert.Equal(1, operation.DisposeCalls);
        Assert.Equal(sourceBytes, await File.ReadAllBytesAsync(
            Path.Combine(sourcePath, "tool.exe"), token));
    }

    private static async Task<string> CreateSourceAsync(
        string root, CancellationToken cancellationToken)
    {
        string source = Directory.CreateDirectory(
            Path.Combine(root, "source")).FullName;
        Directory.CreateDirectory(Path.Combine(source, "empty"));
        Directory.CreateDirectory(Path.Combine(source, "nested", "deeper"));
        string path = Path.Combine(source, "tool.exe");
        await using var output = new FileStream(path, FileMode.CreateNew,
            FileAccess.Write, FileShare.None, 4096,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        await output.WriteAsync(new byte[] { 1, 2, 3 }, cancellationToken);
        await output.FlushAsync(cancellationToken);
        return source;
    }

    private static async Task<SoftwarePackagePreview> InspectSourceAsync(
        string path, CancellationToken cancellationToken) =>
        await new SoftwarePackageInspector().InspectAsync(
            new SoftwarePreviewRequest(
                path, SoftwarePackageSourceKind.Directory),
            cancellationToken);

    private static SuppliedOperation CreateOperation(
        string dataRoot, out ManagedLease lease)
    {
        string workParent = Directory.CreateDirectory(Path.Combine(
            dataRoot, SpaceDescriptorContract.WorkDirectory)).FullName;
        Guid operationId = Guid.NewGuid();
        string operationRoot = Directory.CreateDirectory(Path.Combine(
            workParent, ".tracefold-work-" + operationId.ToString("N"))).FullName;
        var operation = new SuppliedOperation(
            operationId, ResolveSnapshot(operationRoot));
        lease = new ManagedLease(ResolveSnapshot(dataRoot), operation);
        return operation;
    }

    private static RootIdentitySnapshot ResolveSnapshot(string path)
    {
        using RootIdentityProbeResult result =
            new Win32RootIdentityResolver().Probe(path);
        if (result.State != RootIdentityProbeState.VerifiedExistingDirectory
            || result.Handle is null)
            throw new IOException("fixture.physical_identity_required");
        return result.Handle.Snapshot;
    }

    private sealed class ManagedLease : IRootClaimLease, IManagedSpaceOperations
    {
        private readonly SuppliedOperation _operation;

        public ManagedLease(
            RootIdentitySnapshot dataRoot,
            SuppliedOperation operation)
        {
            _operation = operation;
            var descriptor = new SpaceDescriptor(
                new SpaceId(Guid.NewGuid()), "Software association test");
            Context = new SpaceContext(
                descriptor, dataRoot, new string('C', 64));
            Reference = new RootClaimLeaseReference(
                Guid.NewGuid(), Guid.NewGuid(), descriptor.SpaceId,
                dataRoot.Identity);
        }

        public SpaceContext Context { get; }
        public RootClaimLeaseReference Reference { get; }

        public ValueTask<IManagedSpaceOperation> CreateOwnedWorkRootAsync(
            ManagedWorkRootPurpose purpose,
            CancellationToken cancellationToken)
        {
            Assert.Equal(ManagedWorkRootPurpose.TemporaryWork, purpose);
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult<IManagedSpaceOperation>(_operation);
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
        RootIdentitySnapshot root) : IManagedSpaceOperation
    {
        public Guid OperationId { get; } = operationId;
        public ManagedWorkRootPurpose Purpose => ManagedWorkRootPurpose.TemporaryWork;
        public RootIdentitySnapshot Root => DisposeCalls == 0
            ? root
            : throw new ObjectDisposedException(nameof(SuppliedOperation));
        public int DisposeCalls { get; private set; }

        public void Dispose() => DisposeCalls++;
        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
