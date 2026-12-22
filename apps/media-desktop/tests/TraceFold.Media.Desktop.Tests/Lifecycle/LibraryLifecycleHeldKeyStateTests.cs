using TraceFold.Media.Application.Library;
using TraceFold.Media.Infrastructure.LibraryLifecycle;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Lifecycle;

public sealed class LibraryLifecycleHeldKeyStateTests
{
    [Fact]
    public void Existing_single_path_mutation_semantics_are_unchanged()
    {
        var state = new LibraryLifecycleHeldKeyState();
        var mutation = new object();
        Guid assetId = Guid.NewGuid();

        Assert.True(state.TryMutation(
            mutation,
            assetId,
            "current.png"));
        Assert.True(state.ReaderConflicts(
            assetId,
            "current.png"));
        Assert.True(state.MutationConflicts(
            assetId,
            "other.png"));
        Assert.False(state.TryRead(
            new object(),
            assetId,
            "current.png"));

        state.MutationClosed(mutation);

        Assert.False(state.ReaderConflicts(
            assetId,
            "current.png"));
        Assert.True(state.TryRead(
            new object(),
            assetId,
            "current.png"));
    }

    [Fact]
    public void Reassociation_reserves_old_and_target_with_one_write_entry()
    {
        var state = new LibraryLifecycleHeldKeyState();
        var mutation = new object();
        Guid assetId = Guid.NewGuid();

        Assert.True(state.TryReassociationMutation(
            mutation,
            assetId,
            ["missing.png", "actual.png"]));
        Assert.True(state.ReaderConflicts(
            assetId,
            "missing.png"));
        Assert.True(state.ReaderConflicts(
            assetId,
            "actual.png"));
        Assert.False(state.TryRead(
            new object(),
            null,
            "actual.png"));
        Assert.True(state.MutationConflicts(
            assetId,
            "actual.png"));

        state.MutationClosed(mutation);

        Assert.False(state.ReaderConflicts(
            assetId,
            "missing.png"));
        Assert.False(state.ReaderConflicts(
            assetId,
            "actual.png"));
    }

    [Fact]
    public async Task Drive_letter_and_volume_guid_resolve_to_the_same_root_identity()
    {
        DirectoryInfo first = Directory.CreateTempSubdirectory(
            "tracefold-d2-root-alias-");
        DirectoryInfo second = Directory.CreateTempSubdirectory(
            "tracefold-d2-root-other-");
        try
        {
            var resolver = new Win32RootIdentityResolver();
            using var driveLetter =
                resolver.Resolve(first.FullName);
            using var volumeGuid = resolver.Resolve(
                driveLetter.Snapshot.CanonicalPath);
            using var different =
                resolver.Resolve(second.FullName);
            string candidate = Path.Combine(
                first.FullName,
                "candidate.png");
            File.WriteAllBytes(candidate, [1, 2, 3]);
            string otherPath = Path.Combine(
                first.FullName,
                "other.png");
            File.WriteAllBytes(otherPath, [4, 5, 6]);
            var comparer = new Win32LibraryPathIdentityComparer();

            Assert.Equal(
                driveLetter.Snapshot.Identity,
                volumeGuid.Snapshot.Identity);
            Assert.NotEqual(
                driveLetter.Snapshot.Identity,
                different.Snapshot.Identity);
            LibraryPathIdentityResult same =
                await comparer.CompareDirectChildAsync(
                    volumeGuid.Snapshot.CanonicalPath,
                    candidate,
                    TestContext.Current.CancellationToken);
            Assert.True(same.IsDirectChild);
            Assert.Equal("candidate.png", same.Filename);
            string expectedCanonicalCandidate = Path.Combine(
                volumeGuid.Snapshot.CanonicalPath,
                "candidate.png");
            Assert.Equal(
                expectedCanonicalCandidate,
                same.CanonicalCandidatePath);

            using (FileStream stream = new(
                candidate,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read))
            {
                _ = Win32RootIdentityResolver
                    .ReadExactRegularFileIdentity(
                        stream,
                        same.CanonicalCandidatePath!);
                SpaceClaimException changed =
                    Assert.Throws<SpaceClaimException>(() =>
                        Win32RootIdentityResolver
                            .ReadExactRegularFileIdentity(
                                stream,
                                Path.Combine(
                                    volumeGuid.Snapshot.CanonicalPath,
                                    "other.png")));
                Assert.Equal(
                    "migration.file_handle_or_path_changed",
                    changed.Message);
            }

            LibraryPathIdentityResult otherResult =
                await comparer.CompareDirectChildAsync(
                    different.Snapshot.CanonicalPath,
                    candidate,
                    TestContext.Current.CancellationToken);
            Assert.False(otherResult.IsDirectChild);

            string directory = Path.Combine(
                first.FullName,
                "directory");
            Directory.CreateDirectory(directory);
            LibraryPathIdentityResult directoryResult =
                await comparer.CompareDirectChildAsync(
                    volumeGuid.Snapshot.CanonicalPath,
                    directory,
                    TestContext.Current.CancellationToken);
            Assert.False(directoryResult.IsDirectChild);
            Assert.Equal(
                LibraryMissingReassociationErrorCodes
                    .CandidateUnavailable,
                directoryResult.ErrorCode);

            string link = Path.Combine(
                first.FullName,
                "link.png");
            try
            {
                File.CreateSymbolicLink(link, candidate);
            }
            catch (Exception error) when (
                error is UnauthorizedAccessException
                    or IOException
                    or PlatformNotSupportedException)
            {
                Assert.Skip(
                    "Symbolic-link creation is unavailable for this test host.");
            }
            LibraryPathIdentityResult linkResult =
                await comparer.CompareDirectChildAsync(
                    volumeGuid.Snapshot.CanonicalPath,
                    link,
                    TestContext.Current.CancellationToken);
            Assert.False(linkResult.IsDirectChild);
            Assert.Equal(
                LibraryMissingReassociationErrorCodes
                    .CandidateUnavailable,
                linkResult.ErrorCode);
        }
        finally
        {
            first.Delete(recursive: true);
            second.Delete(recursive: true);
        }
    }
}
