using System.Text;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Spaces;

/// <summary>
/// Unexecuted tiny OWNED FILESYSTEM fault adapters, not real Win32 1176/1177
/// reproduction or Native proof. No discovery I/O. Explicit dedicated
/// TRACEFOLD_SPACES_FIXTURE_ROOT required; artifacts/snapshots retained.
/// </summary>
[Trait("Effects", "OwnedFilesystemFaultFixture")]
public sealed class SpaceMetadataPublicationFaultTests
{
    [Fact]
    public void Injected_1176_old_canonical_is_observed_not_assumed()
    {
        string target = NewTarget();
        byte[] old = Encoding.UTF8.GetBytes("old-current");
        byte[] next = Encoding.UTF8.GetBytes("new-current");
        WriteNew(target, old);
        SpaceMetadataPublicationException failure = Assert.Throws<SpaceMetadataPublicationException>(() =>
            SpaceMetadataPublication.Publish(target, old, next, replaceForFixture: (_, _, _) =>
                throw new IOException("fixture.injected_1176", unchecked((int)0x80070498))));
        Assert.Equal(SpaceMetadataCurrentState.OldCurrent, failure.CurrentState);
        Assert.False(failure.RecoveryAttempted);
        Assert.Equal(old, File.ReadAllBytes(target));
        Assert.Contains(failure.Observations, o => o.Role == "old-snapshot" && o.MatchesOld);
    }

    [Fact]
    public void Injected_1177_missing_canonical_recovers_only_verified_old_snapshot()
    {
        string target = NewTarget();
        byte[] old = Encoding.UTF8.GetBytes("old-current");
        byte[] next = Encoding.UTF8.GetBytes("new-current");
        WriteNew(target, old);
        SpaceMetadataPublicationException failure = Assert.Throws<SpaceMetadataPublicationException>(() =>
            SpaceMetadataPublication.Publish(target, old, next, replaceForFixture: (_, canonical, backup) =>
            {
                File.Move(canonical, backup, overwrite: false);
                throw new IOException("fixture.injected_1177", unchecked((int)0x80070499));
            }));
        Assert.Equal(SpaceMetadataCurrentState.Missing, failure.BeforeRecovery);
        Assert.Equal(SpaceMetadataCurrentState.OldCurrent, failure.CurrentState);
        Assert.True(failure.RecoveryAttempted);
        Assert.Equal(old, File.ReadAllBytes(target));
        Assert.Contains(failure.Observations, o => o.Role == "pending" && o.MatchesNew);
        Assert.Contains(failure.Observations, o => o.Role == "backup" && o.MatchesOld);
    }

    [Fact]
    public void Error_after_new_canonical_is_reported_new_not_false_uncommitted()
    {
        string target = NewTarget();
        byte[] old = Encoding.UTF8.GetBytes("old-current");
        byte[] next = Encoding.UTF8.GetBytes("new-current");
        WriteNew(target, old);
        SpaceMetadataPublicationException failure = Assert.Throws<SpaceMetadataPublicationException>(() =>
            SpaceMetadataPublication.Publish(target, old, next, replaceForFixture: (pending, canonical, backup) =>
            {
                File.Move(canonical, backup, overwrite: false);
                File.Move(pending, canonical, overwrite: false);
                throw new IOException("fixture.error_after_new_current");
            }));
        Assert.Equal(SpaceMetadataCurrentState.NewCurrent, failure.CurrentState);
        Assert.False(failure.RecoveryAttempted);
        Assert.Equal(next, File.ReadAllBytes(target));
    }

    [Fact]
    public void Missing_canonical_without_verified_snapshot_is_not_reported_old()
    {
        string target = NewTarget();
        byte[] old = Encoding.UTF8.GetBytes("old-current");
        byte[] next = Encoding.UTF8.GetBytes("new-current");
        WriteNew(target, old);
        SpaceMetadataPublicationException failure = Assert.Throws<SpaceMetadataPublicationException>(() =>
            SpaceMetadataPublication.Publish(target, old, next, replaceForFixture: (_, canonical, backup) =>
            {
                File.Move(canonical, backup, overwrite: false);
                string snapshot = backup[..^".replace-backup".Length] + ".old-snapshot";
                File.Move(snapshot, snapshot + ".retained", overwrite: false); // Exact fixture evidence retained.
                throw new IOException("fixture.missing_snapshot");
            }));
        Assert.Equal(SpaceMetadataCurrentState.Missing, failure.CurrentState);
        Assert.False(failure.RecoveryAttempted);
        Assert.Contains(failure.Observations, o => o.Role == "backup" && o.MatchesOld);
    }

    [Fact]
    public void Unknown_canonical_is_not_overwritten_by_old_snapshot()
    {
        string target = NewTarget();
        byte[] old = Encoding.UTF8.GetBytes("old-current");
        byte[] next = Encoding.UTF8.GetBytes("new-current");
        byte[] other = Encoding.UTF8.GetBytes("unknown-other");
        WriteNew(target, old);
        SpaceMetadataPublicationException failure = Assert.Throws<SpaceMetadataPublicationException>(() =>
            SpaceMetadataPublication.Publish(target, old, next, replaceForFixture: (_, canonical, backup) =>
            {
                File.Move(canonical, backup, overwrite: false);
                WriteNew(canonical, other);
                throw new IOException("fixture.unknown_canonical");
            }));
        Assert.Equal(SpaceMetadataCurrentState.Unknown, failure.CurrentState);
        Assert.False(failure.RecoveryAttempted);
        Assert.Equal(other, File.ReadAllBytes(target));
    }

    private static string NewTarget()
    {
        string root = Environment.GetEnvironmentVariable("TRACEFOLD_SPACES_FIXTURE_ROOT")
            ?? throw new InvalidOperationException("test.explicit_owned_fixture_root_required");
        if (!Path.IsPathFullyQualified(root) || (File.GetAttributes(root) & FileAttributes.Directory) == 0)
        {
            throw new InvalidOperationException("test.existing_owned_fixture_root_required");
        }
        return Path.Combine(root, "metadata-" + Guid.NewGuid().ToString("N") + ".fixture");
    }

    private static void WriteNew(string path, byte[] bytes)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(bytes);
        stream.Flush(flushToDisk: true);
    }
}
