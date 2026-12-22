using TraceFold.Media.Application.Backup;
using Xunit;

namespace TraceFold.Media.Application.Tests.Backup;

public sealed class UserDataBackupOriginalSelectionPolicyTests
{
    [Fact]
    public void Stored_paths_use_portable_separators()
    {
        string path =
            UserDataBackupOriginalSelectionPolicy.BuildStoredRelativePath(
                "library",
                @"albums\cover.jpg");

        Assert.Equal("originals/library/albums/cover.jpg", path);
    }

    [Fact]
    public void Duplicate_member_identity_is_rejected()
    {
        UserDataBackupOriginalSelection first = Selection(@"albums\cover.jpg");
        UserDataBackupOriginalSelection duplicate = Selection(
            "albums/cover.jpg");

        UserDataBackupException exception =
            Assert.Throws<UserDataBackupException>(() =>
                UserDataBackupOriginalSelectionPolicy.Validate(
                    [first, duplicate]));

        Assert.Equal(
            "backup.originals_selection_duplicate",
            exception.Code);
    }

    [Theory]
    [InlineData("../outside.jpg")]
    [InlineData("C:\\outside.jpg")]
    [InlineData("albums/../outside.jpg")]
    public void Unsafe_member_paths_are_rejected(string relativePath)
    {
        Assert.Throws<UserDataBackupException>(() =>
            UserDataBackupOriginalSelectionPolicy.BuildStoredRelativePath(
                "library",
                relativePath));
    }

    [Fact]
    public void Invalid_expected_hash_is_rejected()
    {
        UserDataBackupOriginalSelection selection =
            Selection("asset.jpg") with
            {
                ExpectedSha256 = "not-a-sha256"
            };

        Assert.Throws<UserDataBackupException>(() =>
            UserDataBackupOriginalSelectionPolicy.Validate([selection]));
    }

    private static UserDataBackupOriginalSelection Selection(
        string relativePath) =>
        new(
            "library",
            relativePath,
            "v1",
            3,
            new string('A', 64));
}
