using TraceFold.Media.Application.Software;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Software;
using TraceFold.Media.Infrastructure.Spaces;
using TraceFold.Media.Infrastructure.Tests.Support;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Software;

[Trait("Effects", "OwnedSoftwareStagedPublicationAck")]
public sealed class SoftwareStagedPublicationAckTests
{
    [Fact]
    public async Task Publication_parent_waits_for_the_same_staged_objects_close_ack()
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("fixture.windows_identity_required");
        CancellationToken token = TestContext.Current.CancellationToken;
        TestDirectory fixture = TestDirectory.Create();
        ISoftwareStagedPackage? staged = null;
        ISoftwarePublicationCloseAcknowledgement? acknowledgement = null;
        Exception? terminalFailure = null;
        try
        {
            string sourcePath = Directory.CreateDirectory(
                Path.Combine(fixture.Path, "source")).FullName;
            await WriteNewAsync(Path.Combine(sourcePath, "a.bin"),
                new byte[] { 1, 2, 3 }, token);
            await WriteNewAsync(Path.Combine(sourcePath, "z.bin"),
                new byte[] { 4, 5, 6 }, token);
            SoftwarePackagePreview source = await InspectAsync(sourcePath, token);
            var operation = CreateOperation(fixture.Path, out ManagedLease lease);
            int deleteAttempts = 0;
            var cleanupFailure = new IOException(
                "fixture.publication_cleanup_failure");
            var stager = new SoftwarePackageStager
            {
                DeleteFaultForFixture = _ =>
                    Interlocked.Increment(ref deleteAttempts) == 2
                        ? cleanupFailure
                        : null
            };
            staged = await stager.StageManagedAsync(
                lease, source, new SoftwarePreviewLimits(), token);
            string payloadPath = staged.PayloadPath;
            string firstPayloadFile = Path.Combine(payloadPath, "a.bin");
            string remainingPayloadFile = Path.Combine(payloadPath, "z.bin");
            acknowledgement =
                Assert.IsAssignableFrom<ISoftwarePublicationCloseAcknowledgement>(
                    staged);
            Directory.CreateDirectory(Path.Combine(
                fixture.Path, SpaceDescriptorContract.SoftwareDirectory));
            var publication = new MemoryPublicationUse(fixture.Path);
            publication.Use.AttachOwnedResources(staged, token);
            Assert.False(acknowledgement.SoftwarePublicationCloseConfirmed);

            await Assert.ThrowsAsync<SoftwareStagingException>(() =>
                publication.Use.DisposeAsync().AsTask());

            Assert.False(acknowledgement.SoftwarePublicationCloseConfirmed);
            Assert.True(publication.Use.CloseFailed);
            Assert.Equal(0, publication.Releases);
            Assert.Equal(0, operation.DisposeCalls);
            Assert.False(staged.OperationReleased);
            Assert.False(File.Exists(firstPayloadFile));
            Assert.True(File.Exists(remainingPayloadFile));

            await staged.DisposeAsync();
            Assert.True(acknowledgement.SoftwarePublicationCloseConfirmed);
            Assert.Equal(1, operation.DisposeCalls);
            Assert.Equal(0, publication.Releases);

            await publication.Use.RetryCloseAsync(token);
            Assert.Equal(1, publication.Releases);
            Assert.False(publication.Use.CloseFailed);
            await publication.Use.DisposeAsync();
            Assert.Equal(1, publication.Releases);
            Assert.Equal(new byte[] { 1, 2, 3 },
                await File.ReadAllBytesAsync(
                    Path.Combine(sourcePath, "a.bin"), token));
            Assert.Equal(new byte[] { 4, 5, 6 },
                await File.ReadAllBytesAsync(
                    Path.Combine(sourcePath, "z.bin"), token));
        }
        catch (Exception failure)
        {
            terminalFailure = failure;
        }
        finally
        {
            if (staged is not null
                && acknowledgement?.SoftwarePublicationCloseConfirmed != true)
            {
                try { await staged.DisposeAsync(); }
                catch (Exception cleanupFailure)
                {
                    terminalFailure = terminalFailure is null
                        ? cleanupFailure
                        : new AggregateException(
                            terminalFailure, cleanupFailure);
                }
            }
            if (terminalFailure is null)
            {
                try { fixture.Dispose(); }
                catch (Exception cleanupFailure)
                {
                    terminalFailure = cleanupFailure;
                }
            }
            if (terminalFailure is not null)
            {
                terminalFailure.Data["fixture.ownedRoot"] = fixture.Path;
                System.Runtime.ExceptionServices.ExceptionDispatchInfo
                    .Capture(terminalFailure).Throw();
            }
        }
    }

    private static async Task<SoftwarePackagePreview> InspectAsync(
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

    private static async Task WriteNewAsync(
        string path, byte[] content, CancellationToken cancellationToken)
    {
        await using var output = new FileStream(path, FileMode.CreateNew,
            FileAccess.Write, FileShare.None, 4096,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        await output.WriteAsync(content, cancellationToken);
        await output.FlushAsync(cancellationToken);
    }

    private sealed class MemoryPublicationUse
    {
        public MemoryPublicationUse(string dataRoot)
        {
            RootIdentitySnapshot data = ResolveSnapshot(dataRoot);
            RootIdentitySnapshot software = ResolveSnapshot(
                Path.Combine(dataRoot, SpaceDescriptorContract.SoftwareDirectory));
            var role = new SoftwarePublicationRole(data, software);
            var descriptor = new SpaceDescriptor(
                new SpaceId(Guid.NewGuid()), "Staged Ack test");
            Use = new AdmittedSoftwarePublicationUse(
                Guid.NewGuid(),
                WriterSessionReference.ForManaged(
                    descriptor.SpaceId, Guid.NewGuid(), Guid.NewGuid()),
                new NeverResolve(),
                (_, _, _, callbackToken) =>
                {
                    callbackToken.ThrowIfCancellationRequested();
                    return role;
                },
                (_, _, _) => throw new InvalidOperationException(
                    "fixture.source_operation_must_not_be_read"),
                () => Releases++,
                _ => CloseUncertainCalls++);
            Use.Initialize(TestContext.Current.CancellationToken);
        }

        public AdmittedSoftwarePublicationUse Use { get; }
        public int Releases { get; private set; }
        public int CloseUncertainCalls { get; private set; }
    }

    private sealed class NeverResolve : ISpaceRootIdentityResolver
    {
        public IRootIdentityHandle Resolve(string directoryPath) =>
            throw new InvalidOperationException("fixture.unexpected_resolve");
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
                new SpaceId(Guid.NewGuid()), "Staged Ack staging test");
            Context = new SpaceContext(
                descriptor, dataRoot, new string('D', 64));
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
