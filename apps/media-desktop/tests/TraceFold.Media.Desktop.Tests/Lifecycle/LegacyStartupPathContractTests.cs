using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Lifecycle;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Lifecycle;

public sealed class LegacyStartupPathContractTests
{
    [Fact]
    public void Admitted_volume_guid_paths_are_bound_without_lexical_drive_letter_comparison()
    {
        AppDataPaths requested = Paths(@"T:\TraceFold");
        AppDataPaths admitted = Paths(
            @"\\?\Volume{11111111-1111-1111-1111-111111111111}\TraceFold");
        var session = new ExplicitStartupSession(admitted);

        AppDataPaths bound =
            LegacyStartupPathContract.RequireAdmittedStartupPaths(session);
        LegacyStartupPathContract.RequireBoundStartupPaths(session, bound);

        Assert.Same(admitted, bound);
        Assert.NotEqual(requested.RootDirectory, bound.RootDirectory);
        DesktopLaunchContractException mismatch =
            Assert.Throws<DesktopLaunchContractException>(
            () => LegacyStartupPathContract.RequireBoundStartupPaths(
                session,
                requested));
        Assert.Equal(
            "w1.legacy_launch_paths_mismatch",
            mismatch.Code);
    }

    private static AppDataPaths Paths(string root) =>
        new(
            root,
            Path.Combine(root, "database", "media-desktop.db"),
            Path.Combine(root, "logs"),
            Path.Combine(root, "work"));

    private sealed class ExplicitStartupSession(AppDataPaths startupPaths)
        : ILegacyStartupSession
    {
        public AppDataPaths StartupPaths { get; } = startupPaths;
        public WriterSessionReference Reference => default!;
        public long Revision => 1;
        public IReadOnlyList<WriterRootReservation> UsedRootUnion => [];

        public ValueTask ReserveExistingRootsAsync(
            IEnumerable<string> existingWriteRoots,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ValueTask<ILegacyWriterUse> BeginUseAsync(
            IEnumerable<string> existingWriteRoots,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ValueTask<ILegacyCreatedRootUse> CreateContainedRootAsync(
            string existingParentDirectory,
            string directoryName,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ValueTask CompleteDrainAsync(CancellationToken cancellationToken) =>
            ValueTask.CompletedTask;

        public ValueTask<ILegacySpaceOperation> CreateOwnedWorkRootAsync(
            LegacyWorkRootPurpose purpose,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ValueTask<ILegacySpaceOperation> CreateOwnedBackupRootAsync(
            string existingDestinationParent,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
