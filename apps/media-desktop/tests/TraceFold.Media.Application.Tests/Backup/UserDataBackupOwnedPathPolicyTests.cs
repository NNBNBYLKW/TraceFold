using TraceFold.Media.Application.Backup;
using Xunit;

namespace TraceFold.Media.Application.Tests.Backup;

public sealed class UserDataBackupOwnedPathPolicyTests
{
    [Fact]
    public void Direct_child_resolution_rejects_traversal_and_multisegment_names()
    {
        string parent = Path.Combine(Path.GetTempPath(), "tracefold-backup-parent");

        Assert.Throws<ArgumentException>(() =>
            UserDataBackupOwnedPathPolicy.RequireDirectChild(
                parent,
                "../escape",
                nameof(parent)));
        Assert.Throws<ArgumentException>(() =>
            UserDataBackupOwnedPathPolicy.RequireDirectChild(
                parent,
                @"child\escape",
                nameof(parent)));
    }

    [Fact]
    public void Source_database_must_remain_below_the_explicit_data_root()
    {
        string root = Path.Combine(Path.GetTempPath(), "tracefold-data-root");
        string outside = Path.Combine(
            Path.GetDirectoryName(root)!,
            "outside.db");

        string contained = UserDataBackupOwnedPathPolicy.RequireContainedFile(
            root,
            Path.Combine(root, "media-desktop.db"),
            "candidate");

        Assert.True(Path.IsPathFullyQualified(contained));
        Assert.Throws<ArgumentException>(() =>
            UserDataBackupOwnedPathPolicy.RequireContainedFile(
                root,
                outside,
                "candidate"));
    }

    [Fact]
    public void Root_overlap_rejects_case_variants_and_nested_roots()
    {
        string root = Path.Combine(Path.GetTempPath(), "TraceFoldBackupRoots");
        string nested = Path.Combine(root, "library");

        Assert.Throws<ArgumentException>(() =>
            UserDataBackupOwnedPathPolicy.RequireNonOverlappingRoots(
                [root, root.ToUpperInvariant()],
                "roots"));
        Assert.Throws<ArgumentException>(() =>
            UserDataBackupOwnedPathPolicy.RequireNonOverlappingRoots(
                [root, nested],
                "roots"));
    }

    [Theory]
    [InlineData("../outside.jpg")]
    [InlineData("library/../outside.jpg")]
    [InlineData(@"library\..\outside.jpg")]
    [InlineData("C:\\outside.jpg")]
    public void Unsafe_manifest_member_paths_are_rejected(string value)
    {
        Assert.False(UserDataBackupOwnedPathPolicy.IsSafeRelativePath(value));
    }
}
