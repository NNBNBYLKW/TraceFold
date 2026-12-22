using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Preferences;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Backup;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Spaces;
using TraceFold.Media.Infrastructure.Tests.Support;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Backup;

public sealed class UserDataRestoreNewSpacePreparerTests
{
    private static readonly DateTimeOffset Instant =
        DateTimeOffset.Parse("2026-10-25T10:00:00Z");

    [Fact]
    public async Task New_space_apply_copies_selected_originals_and_keeps_reconfirmation()
    {
        using TestDirectory directory = TestDirectory.Create();
        StageFixture fixture = await CreateStageAsync(
            directory,
            includeOriginals: true,
            originalRootKey: "library");
        string spacesParent = Path.Combine(directory.Path, "spaces");
        Directory.CreateDirectory(spacesParent);
        var creator = new FakeCreator(conflictDatabase: false);
        var service = new UserDataRestoreNewSpacePreparer(creator);
        SpaceDescriptor descriptorTemplate = new(
            fixture.SourceSpaceId,
            "Restored space");

        UserDataRestorePreparedNewSpace prepared =
            await service.PrepareAsync(
                Request(
                    fixture.Preview,
                    descriptorTemplate,
                    spacesParent,
                    "restored-space"),
                TestContext.Current.CancellationToken);

        Assert.Equal(UserDataRestoreNewSpaceState.Prepared, prepared.State);
        Assert.Equal(0, creator.CreateCalls);
        UserDataRestoreSourceDescriptorProvenance sourceDescriptor =
            Assert.IsType<UserDataRestoreSourceDescriptorProvenance>(
                prepared.SourceDescriptor);
        Assert.Equal(
            fixture.SourceSpaceId.ToString(),
            sourceDescriptor.SourceSpaceId);
        Assert.Equal(2, prepared.Originals.Length);
        Assert.Empty(prepared.OriginalIssues);
        Assert.Equal(
            UserDataBackupCompleteness.CompleteWithOriginals,
            prepared.OriginalCompleteness);
        Assert.Single(prepared.Reconfirmations);

        UserDataRestoreAppliedNewSpace applied =
            await service.ApplyNewAsync(
                prepared,
                TestContext.Current.CancellationToken);

        Assert.Equal(UserDataRestoreNewSpaceState.Applied, applied.State);
        Assert.Equal(
            fixture.Preview.Manifest.BackupId,
            applied.BackupId);
        Assert.NotEqual(descriptorTemplate.SpaceId, applied.SpaceId);
        Assert.NotEqual(fixture.SourceSpaceId, applied.SpaceId);
        Assert.Equal(1, creator.CreateCalls);
        Assert.Equal(1, creator.CompleteCalls);
        Assert.Equal(1, applied.PathRebase.RebasedSourceFileCount);
        Assert.Equal(1, applied.PathRebase.RebasedActiveSourceFileCount);
        Assert.Equal(0, applied.PathRebase.MissingActiveSourceFileCount);
        Assert.Equal(2, applied.OriginalCopyCount);
        Assert.Equal(
            UserDataBackupCompleteness.CompleteWithOriginals,
            applied.OriginalCompleteness);
        Assert.True(File.Exists(applied.DatabasePath));
        Assert.Equal(
            applied.DatabaseSha256,
            await ComputeSha256Async(applied.DatabasePath));
        Assert.True(File.Exists(
            Path.Combine(applied.DataRoot, "ui-preferences.json")));
        Assert.Equal(
            fixture.PreferenceBytes,
            await File.ReadAllBytesAsync(
                Path.Combine(applied.DataRoot, "ui-preferences.json"),
                TestContext.Current.CancellationToken));
        Assert.Equal(
            fixture.LibraryBytes,
            await File.ReadAllBytesAsync(
                Path.Combine(
                    applied.DataRoot,
                    "library",
                    "asset.txt"),
                TestContext.Current.CancellationToken));
        Assert.Equal(
            fixture.InboxBytes,
            await File.ReadAllBytesAsync(
                Path.Combine(
                    applied.DataRoot,
                    "inbox",
                    "photo.jpg"),
                TestContext.Current.CancellationToken));

        Assert.Equal(
            Path.Combine(applied.DataRoot, "inbox"),
            await ScalarStringAsync(
                applied.DatabasePath,
                "SELECT InboxDirectory FROM app_settings WHERE Id = 1"));
        Assert.Equal(
            Path.Combine(applied.DataRoot, "library"),
            await ScalarStringAsync(
                applied.DatabasePath,
                "SELECT LibraryDirectory FROM app_settings WHERE Id = 1"));
        Assert.Equal(
            Path.Combine(applied.DataRoot, "work"),
            await ScalarStringAsync(
                applied.DatabasePath,
                "SELECT WorkDirectory FROM app_settings WHERE Id = 1"));
        Assert.Equal(
            Path.Combine(
                applied.DataRoot,
                "inbox",
                "photo.jpg"),
            await ScalarStringAsync(
                applied.DatabasePath,
                "SELECT active_path_key FROM source_files"));
        Assert.Equal(
            "recoveryblocked",
            await ScalarStringAsync(
                applied.DatabasePath,
                "SELECT stage FROM ingest_operations"));
        Assert.Equal(
            "staged",
            await ScalarStringAsync(
                applied.DatabasePath,
                "SELECT recovery_blocked_from_stage "
                    + "FROM ingest_operations"));
        Assert.Equal(
            UserDataRestoreReconfirmationMarker.Ingest,
            await ScalarStringAsync(
                applied.DatabasePath,
                "SELECT error_code FROM ingest_operations"));
        Assert.True(File.Exists(sourceDescriptor.StagedPath));
        Assert.Equal(
            fixture.SourceSpaceId,
            SpaceDescriptorCodec.Deserialize(
                await File.ReadAllBytesAsync(
                    sourceDescriptor.StagedPath,
                    TestContext.Current.CancellationToken)).SpaceId);
        Assert.Equal(
            applied.SpaceId,
            SpaceDescriptorCodec.Deserialize(
                await File.ReadAllBytesAsync(
                    Path.Combine(applied.DataRoot, "space.json"),
                    TestContext.Current.CancellationToken)).SpaceId);
    }

    [Fact]
    public async Task Release_failure_after_initialization_preserves_applied_identity()
    {
        using TestDirectory directory = TestDirectory.Create();
        StageFixture fixture = await CreateStageAsync(
            directory,
            includeOriginals: false);
        string spacesParent = Path.Combine(directory.Path, "spaces");
        Directory.CreateDirectory(spacesParent);
        var creator = new FakeCreator(
            conflictDatabase: false,
            failOnLeaseDispose: true);
        var service = new UserDataRestoreNewSpacePreparer(creator);
        UserDataRestorePreparedNewSpace prepared =
            await service.PrepareAsync(
                Request(
                    fixture.Preview,
                    Descriptor("Release failure"),
                    spacesParent,
                    "release-failure"),
                TestContext.Current.CancellationToken);

        UserDataRestoreNewSpaceApplyException exception =
            await Assert.ThrowsAsync<UserDataRestoreNewSpaceApplyException>(() =>
                service.ApplyNewAsync(
                    prepared,
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            UserDataRestoreNewSpaceErrorCode.CleanupFailed,
            exception.Code);
        Assert.Equal("release-lease", exception.Phase);
        Assert.Equal("committed", exception.RegistrationState);
        UserDataRestoreAppliedNewSpace applied =
            Assert.IsType<UserDataRestoreAppliedNewSpace>(
                exception.Applied);
        Assert.Equal(
            UserDataRestoreNewSpaceState.Applied,
            applied.State);
        Assert.Equal(exception.SpaceId, applied.SpaceId);
        Assert.Contains(
            exception.KnownOwnedPaths,
            path => StringComparer.OrdinalIgnoreCase.Equals(
                path,
                applied.DataRoot));
        Assert.Equal(1, creator.CompleteCalls);
    }

    [Fact]
    public async Task Release_failure_does_not_replace_the_primary_apply_failure()
    {
        using TestDirectory directory = TestDirectory.Create();
        StageFixture fixture = await CreateStageAsync(
            directory,
            includeOriginals: false);
        string spacesParent = Path.Combine(directory.Path, "spaces");
        Directory.CreateDirectory(spacesParent);
        var creator = new FakeCreator(
            conflictDatabase: true,
            failOnLeaseDispose: true);
        var service = new UserDataRestoreNewSpacePreparer(creator);
        UserDataRestorePreparedNewSpace prepared =
            await service.PrepareAsync(
                Request(
                    fixture.Preview,
                    Descriptor("Combined failure"),
                    spacesParent,
                    "combined-failure"),
                TestContext.Current.CancellationToken);

        UserDataRestoreNewSpaceApplyException exception =
            await Assert.ThrowsAsync<UserDataRestoreNewSpaceApplyException>(() =>
                service.ApplyNewAsync(
                    prepared,
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            UserDataRestoreNewSpaceErrorCode.ApplyFailed,
            exception.Code);
        Assert.Equal("database-copy", exception.Phase);
        Assert.Equal("committed", exception.RegistrationState);
        Assert.NotNull(exception.SpaceId);
        Assert.NotEmpty(exception.KnownOwnedPaths);
        AggregateException aggregate =
            Assert.IsType<AggregateException>(exception.InnerException);
        Assert.True(aggregate.InnerExceptions.Count >= 2);
        Assert.Contains(
            aggregate.InnerExceptions,
            inner => inner.Message.Contains(
                "exists",
                StringComparison.OrdinalIgnoreCase)
                || inner is IOException);
    }

    [Fact]
    public async Task Cancellation_after_lease_acquisition_preserves_oce_and_target_facts()
    {
        using TestDirectory directory = TestDirectory.Create();
        StageFixture fixture = await CreateStageAsync(
            directory,
            includeOriginals: false);
        string spacesParent = Path.Combine(directory.Path, "spaces");
        Directory.CreateDirectory(spacesParent);
        var canceled = new OperationCanceledException(
            "complete canceled",
            new CancellationToken(canceled: true));
        var creator = new FakeCreator(conflictDatabase: false)
        {
            CompleteException = canceled
        };
        var service = new UserDataRestoreNewSpacePreparer(creator);
        UserDataRestorePreparedNewSpace prepared =
            await service.PrepareAsync(
                Request(
                    fixture.Preview,
                    Descriptor("Cancellation"),
                    spacesParent,
                    "cancellation"),
                TestContext.Current.CancellationToken);

        OperationCanceledException exception =
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                service.ApplyNewAsync(
                    prepared,
                    TestContext.Current.CancellationToken));

        Assert.Same(canceled, exception);
        Assert.Equal(canceled.CancellationToken, exception.CancellationToken);
        Assert.True(
            UserDataProtectionRestoreCancellation.TryGetFailure(
                exception,
                out UserDataProtectionRestoreFailure? failure));
        UserDataProtectionRestoreFailure facts =
            Assert.IsType<UserDataProtectionRestoreFailure>(failure);
        Assert.Equal(
            UserDataProtectionRestoreErrorCode.Cancelled,
            facts.Code);
        Assert.Equal("complete-initialization", facts.Phase);
        Assert.Equal("committed", facts.RegistrationState);
        Assert.NotNull(facts.SpaceId);
        Assert.NotEmpty(facts.KnownOwnedPaths);
        Assert.Null(facts.CleanupFailure);
    }

    [Fact]
    public async Task Post_lease_cancellation_and_release_failure_keep_same_oce()
    {
        using TestDirectory directory = TestDirectory.Create();
        StageFixture fixture = await CreateStageAsync(
            directory,
            includeOriginals: false);
        string spacesParent = Path.Combine(directory.Path, "spaces");
        Directory.CreateDirectory(spacesParent);
        var canceled = new OperationCanceledException(
            "complete canceled",
            new CancellationToken(canceled: true));
        var creator = new FakeCreator(
            conflictDatabase: false,
            failOnLeaseDispose: true)
        {
            CompleteException = canceled
        };
        var service = new UserDataRestoreNewSpacePreparer(creator);
        UserDataRestorePreparedNewSpace prepared =
            await service.PrepareAsync(
                Request(
                    fixture.Preview,
                    Descriptor("Cancellation cleanup"),
                    spacesParent,
                    "cancellation-cleanup"),
                TestContext.Current.CancellationToken);

        OperationCanceledException exception =
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                service.ApplyNewAsync(
                    prepared,
                    TestContext.Current.CancellationToken));

        Assert.Same(canceled, exception);
        Assert.Equal(canceled.CancellationToken, exception.CancellationToken);
        Assert.True(
            UserDataProtectionRestoreCancellation.TryGetFailure(
                exception,
                out UserDataProtectionRestoreFailure? failure));
        UserDataProtectionRestoreFailure facts =
            Assert.IsType<UserDataProtectionRestoreFailure>(failure);
        Assert.Equal("committed", facts.RegistrationState);
        Assert.NotNull(facts.SpaceId);
        Assert.NotEmpty(facts.KnownOwnedPaths);
        Assert.Equal(
            UserDataRestoreNewSpaceErrorCode.CleanupFailed,
            Assert.IsType<UserDataProtectionRestoreCleanupFailure>(
                facts.CleanupFailure).Code);
    }

    [Fact]
    public async Task Metadata_only_apply_marks_non_selected_active_sources_missing()
    {
        using TestDirectory directory = TestDirectory.Create();
        StageFixture fixture = await CreateStageAsync(
            directory,
            includeOriginals: false);
        string spacesParent = Path.Combine(directory.Path, "spaces");
        Directory.CreateDirectory(spacesParent);
        var creator = new FakeCreator(conflictDatabase: false);
        var service = new UserDataRestoreNewSpacePreparer(creator);

        UserDataRestorePreparedNewSpace prepared =
            await service.PrepareAsync(
                Request(
                    fixture.Preview,
                    Descriptor("Metadata restore"),
                    spacesParent,
                    "metadata-restore",
                    UserDataRestoreNewSpaceCreationMode
                        .BootstrapNamespaceAndCreate),
                TestContext.Current.CancellationToken);
        UserDataRestoreAppliedNewSpace applied =
            await service.ApplyNewAsync(
                prepared,
                TestContext.Current.CancellationToken);

        Assert.Equal("not-included", applied.OriginalCompleteness);
        Assert.Equal(1, applied.PathRebase.RebasedSourceFileCount);
        Assert.Equal(0, applied.PathRebase.RebasedActiveSourceFileCount);
        Assert.Equal(1, applied.PathRebase.MissingActiveSourceFileCount);
        Assert.Equal(
            Path.Combine(
                applied.DataRoot,
                "inbox",
                "photo.jpg"),
            await ScalarStringAsync(
                applied.DatabasePath,
                "SELECT normalized_path FROM source_files"));
        Assert.Null(await ScalarNullableStringAsync(
            applied.DatabasePath,
            "SELECT active_path_key FROM source_files"));
        Assert.Equal(
            0L,
            await ScalarInt64Async(
                applied.DatabasePath,
                "SELECT is_present FROM source_files"));
        Assert.Equal(0, creator.CreateCalls);
        Assert.Equal(1, creator.BootstrapCalls);
        Assert.Equal(1, creator.CompleteCalls);
    }

    [Fact]
    public async Task Staging_directory_as_destination_parent_is_rejected_before_creator()
    {
        using TestDirectory directory = TestDirectory.Create();
        StageFixture fixture = await CreateStageAsync(
            directory,
            includeOriginals: false);
        var creator = new FakeCreator(conflictDatabase: false);
        var service = new UserDataRestoreNewSpacePreparer(creator);

        UserDataBackupException exception =
            await Assert.ThrowsAsync<UserDataBackupException>(() =>
                service.PrepareAsync(
                    Request(
                        fixture.Preview,
                        Descriptor("Nested staging"),
                        fixture.Preview.StagingDirectory,
                        "nested-managed"),
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            UserDataRestoreNewSpaceErrorCode.DestinationInvalid,
            exception.Code);
        Assert.Equal(0, creator.CreateCalls);
        Assert.False(Directory.Exists(
            Path.Combine(
                fixture.Preview.StagingDirectory,
                "nested-managed")));
    }

    [Fact]
    public async Task Staging_leaf_as_destination_directory_is_rejected_before_creator()
    {
        using TestDirectory directory = TestDirectory.Create();
        StageFixture fixture = await CreateStageAsync(
            directory,
            includeOriginals: false);
        string? stagingParent =
            Path.GetDirectoryName(fixture.Preview.StagingDirectory);
        Assert.NotNull(stagingParent);
        string? stagingLeaf =
            Path.GetFileName(fixture.Preview.StagingDirectory);
        Assert.False(string.IsNullOrWhiteSpace(stagingLeaf));
        var creator = new FakeCreator(conflictDatabase: false);
        var service = new UserDataRestoreNewSpacePreparer(creator);

        UserDataBackupException exception =
            await Assert.ThrowsAsync<UserDataBackupException>(() =>
                service.PrepareAsync(
                    Request(
                        fixture.Preview,
                        Descriptor("Staging collision"),
                        stagingParent!,
                        stagingLeaf!),
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            UserDataRestoreNewSpaceErrorCode.DestinationInvalid,
            exception.Code);
        Assert.Equal(0, creator.CreateCalls);
    }

    [Fact]
    public async Task Physical_alias_into_staging_is_rejected_before_creator()
    {
        using TestDirectory directory = TestDirectory.Create();
        StageFixture fixture = await CreateStageAsync(
            directory,
            includeOriginals: false);
        string spacesParent = Path.Combine(directory.Path, "spaces");
        Directory.CreateDirectory(spacesParent);
        var creator = new FakeCreator(conflictDatabase: false);
        var identityProbe = new AliasingRootIdentityProbe(
            fixture.Preview.StagingDirectory,
            spacesParent);
        var service = new UserDataRestoreNewSpacePreparer(
            creator,
            rootIdentityProbe: identityProbe);

        UserDataBackupException exception =
            await Assert.ThrowsAsync<UserDataBackupException>(() =>
                service.PrepareAsync(
                    Request(
                        fixture.Preview,
                        Descriptor("Physical alias"),
                        spacesParent,
                        "aliased-target"),
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            UserDataRestoreNewSpaceErrorCode.DestinationInvalid,
            exception.Code);
        Assert.Equal(0, creator.CreateCalls);
        Assert.False(Directory.Exists(
            Path.Combine(spacesParent, "aliased-target")));
    }

    [Fact]
    public async Task Inconsistent_sanitization_state_is_rejected_before_creator()
    {
        using TestDirectory directory = TestDirectory.Create();
        StageFixture fixture = await CreateStageAsync(
            directory,
            includeOriginals: false);
        UserDataRestorePreview inconsistent = fixture.Preview with
        {
            SanitizationState = UserDataRestoreSanitizationState.Sanitized,
            RequiresReconfirmation = false,
            Sanitization = fixture.Preview.Sanitization with
            {
                State = "unknown",
                RequiresReconfirmation = []
            }
        };
        string spacesParent = Path.Combine(directory.Path, "spaces");
        Directory.CreateDirectory(spacesParent);
        var creator = new FakeCreator(conflictDatabase: false);
        var service = new UserDataRestoreNewSpacePreparer(creator);

        UserDataBackupException exception =
            await Assert.ThrowsAsync<UserDataBackupException>(() =>
                service.PrepareAsync(
                    Request(
                        inconsistent,
                        Descriptor("Invalid state"),
                        spacesParent,
                        "invalid-state"),
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            UserDataRestoreNewSpaceErrorCode.PreviewInvalid,
            exception.Code);
        Assert.Equal(0, creator.CreateCalls);
        Assert.False(Directory.Exists(
            Path.Combine(spacesParent, "invalid-state")));
    }

    [Fact]
    public async Task Durable_member_manifest_drift_is_rejected_before_creator()
    {
        using TestDirectory directory = TestDirectory.Create();
        StageFixture fixture = await CreateStageAsync(
            directory,
            includeOriginals: false);
        UserDataRestorePreview drifted = fixture.Preview with
        {
            DurableMembers = fixture.Preview.DurableMembers
                .Select(member => member with
                {
                    RestoreRelativePath = "wrong-role-path"
                })
                .ToArray()
        };
        string spacesParent = Path.Combine(directory.Path, "spaces");
        Directory.CreateDirectory(spacesParent);
        var creator = new FakeCreator(conflictDatabase: false);
        var service = new UserDataRestoreNewSpacePreparer(creator);

        UserDataBackupException exception =
            await Assert.ThrowsAsync<UserDataBackupException>(() =>
                service.PrepareAsync(
                    Request(
                        drifted,
                        Descriptor("Manifest drift"),
                        spacesParent,
                        "manifest-drift"),
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            UserDataRestoreNewSpaceErrorCode.PreviewInvalid,
            exception.Code);
        Assert.Equal(0, creator.CreateCalls);
        Assert.False(Directory.Exists(
            Path.Combine(spacesParent, "manifest-drift")));
    }

    [Fact]
    public async Task Durable_member_staged_path_drift_is_rejected_before_creator()
    {
        using TestDirectory directory = TestDirectory.Create();
        StageFixture fixture = await CreateStageAsync(
            directory,
            includeOriginals: false);
        UserDataRestoreDurableMember member =
            fixture.Preview.DurableMembers.Single(durable =>
                durable.Role == UserDataBackupDurableRole.SpaceDescriptor);
        string alternatePath = Path.Combine(
            fixture.Preview.StagingDirectory,
            "alternate-descriptor.bin");
        File.Copy(member.StagedPath, alternatePath);
        UserDataRestorePreview drifted = fixture.Preview with
        {
            DurableMembers = fixture.Preview.DurableMembers
                .Select(durable =>
                    durable.Role == UserDataBackupDurableRole.SpaceDescriptor
                        ? durable with { StagedPath = alternatePath }
                        : durable)
                .ToArray()
        };
        string spacesParent = Path.Combine(directory.Path, "spaces");
        Directory.CreateDirectory(spacesParent);
        var creator = new FakeCreator(conflictDatabase: false);
        var service = new UserDataRestoreNewSpacePreparer(creator);

        UserDataBackupException exception =
            await Assert.ThrowsAsync<UserDataBackupException>(() =>
                service.PrepareAsync(
                    Request(
                        drifted,
                        Descriptor("Durable path drift"),
                        spacesParent,
                        "durable-path-drift"),
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            UserDataRestoreNewSpaceErrorCode.SourceMemberInvalid,
            exception.Code);
        Assert.Equal(0, creator.CreateCalls);
        Assert.False(Directory.Exists(
            Path.Combine(spacesParent, "durable-path-drift")));
    }

    [Fact]
    public async Task Apply_rechecks_staging_containment_before_creator()
    {
        using TestDirectory directory = TestDirectory.Create();
        StageFixture fixture = await CreateStageAsync(
            directory,
            includeOriginals: false);
        string spacesParent = Path.Combine(directory.Path, "spaces");
        Directory.CreateDirectory(spacesParent);
        var creator = new FakeCreator(conflictDatabase: false);
        var service = new UserDataRestoreNewSpacePreparer(creator);
        UserDataRestorePreparedNewSpace prepared =
            await service.PrepareAsync(
                Request(
                    fixture.Preview,
                    Descriptor("Mutation check"),
                    spacesParent,
                    "mutation-check"),
                TestContext.Current.CancellationToken);
        UserDataRestorePreparedNewSpace mutated = prepared with
        {
            ParentDirectory = fixture.Preview.StagingDirectory
        };

        UserDataRestoreNewSpaceApplyException exception =
            await Assert.ThrowsAsync<UserDataRestoreNewSpaceApplyException>(() =>
                service.ApplyNewAsync(
                    mutated,
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            UserDataRestoreNewSpaceErrorCode.PreviewInvalid,
            exception.Code);
        Assert.Equal("pre-source-validation", exception.Phase);
        Assert.Equal("not-committed", exception.RegistrationState);
        Assert.Equal(0, creator.CreateCalls);
    }

    [Fact]
    public async Task Unsupported_original_root_is_rejected_before_creator()
    {
        using TestDirectory directory = TestDirectory.Create();
        StageFixture fixture = await CreateStageAsync(
            directory,
            includeOriginals: true,
            originalRootKey: "data");
        string spacesParent = Path.Combine(directory.Path, "spaces");
        Directory.CreateDirectory(spacesParent);
        var creator = new FakeCreator(conflictDatabase: false);
        var service = new UserDataRestoreNewSpacePreparer(creator);

        UserDataBackupException exception =
            await Assert.ThrowsAsync<UserDataBackupException>(() =>
                service.PrepareAsync(
                    Request(
                        fixture.Preview,
                        Descriptor("Unsupported original"),
                        spacesParent,
                        "unsupported-original"),
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            UserDataRestoreNewSpaceErrorCode.OriginalRootUnsupported,
            exception.Code);
        Assert.Equal(0, creator.CreateCalls);
        Assert.False(Directory.Exists(
            Path.Combine(spacesParent, "unsupported-original")));
    }

    [Fact]
    public async Task Unknown_staged_schema_is_rejected_before_creator()
    {
        using TestDirectory directory = TestDirectory.Create();
        StageFixture fixture = await CreateStageAsync(
            directory,
            includeOriginals: false);
        await ExecuteAsync(
            fixture.Preview.StagedDatabasePath,
            "ALTER TABLE processing_plan_inputs "
                + "RENAME TO processing_plan_inputs_future");
        var stagedFile = new FileInfo(fixture.Preview.StagedDatabasePath);
        UserDataRestorePreview changedPreview = fixture.Preview with
        {
            StagedDatabaseSha256 = await ComputeSha256Async(
                fixture.Preview.StagedDatabasePath),
            StagedDatabaseByteLength = stagedFile.Length
        };
        string spacesParent = Path.Combine(directory.Path, "spaces");
        Directory.CreateDirectory(spacesParent);
        var creator = new FakeCreator(conflictDatabase: false);
        var service = new UserDataRestoreNewSpacePreparer(creator);

        UserDataBackupException exception =
            await Assert.ThrowsAsync<UserDataBackupException>(() =>
                service.PrepareAsync(
                    Request(
                        changedPreview,
                        Descriptor("Unknown schema"),
                        spacesParent,
                        "unknown-schema"),
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            UserDataRestorePathRebaseErrorCode.SchemaUnknown,
            exception.Code);
        Assert.Equal(0, creator.CreateCalls);
        Assert.False(Directory.Exists(
            Path.Combine(spacesParent, "unknown-schema")));
    }

    [Fact]
    public async Task Partial_original_selection_stays_partial_and_preserves_issues()
    {
        using TestDirectory directory = TestDirectory.Create();
        StageFixture fixture = await CreateStageAsync(
            directory,
            includeOriginals: true,
            includeMissingOriginal: true);
        string spacesParent = Path.Combine(directory.Path, "spaces");
        Directory.CreateDirectory(spacesParent);
        var creator = new FakeCreator(conflictDatabase: false);
        var service = new UserDataRestoreNewSpacePreparer(creator);

        UserDataRestorePreparedNewSpace prepared =
            await service.PrepareAsync(
                Request(
                    fixture.Preview,
                    Descriptor("Partial restore"),
                    spacesParent,
                    "partial-restore"),
                TestContext.Current.CancellationToken);
        UserDataRestoreAppliedNewSpace applied =
            await service.ApplyNewAsync(
                prepared,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            UserDataBackupCompleteness.PartialWithOriginals,
            prepared.OriginalCompleteness);
        Assert.Single(prepared.OriginalIssues);
        Assert.Equal(2, prepared.Originals.Length);
        Assert.Equal(
            UserDataBackupCompleteness.PartialWithOriginals,
            applied.OriginalCompleteness);
        Assert.Single(applied.OriginalIssues);
        Assert.Equal(2, applied.OriginalCopyCount);
        Assert.Equal(1, creator.CompleteCalls);
    }

    [Fact]
    public async Task Failure_after_registration_leaves_pending_target_and_retains_paths()
    {
        using TestDirectory directory = TestDirectory.Create();
        StageFixture fixture = await CreateStageAsync(
            directory,
            includeOriginals: false);
        string spacesParent = Path.Combine(directory.Path, "spaces");
        Directory.CreateDirectory(spacesParent);
        var creator = new FakeCreator(conflictDatabase: true);
        var service = new UserDataRestoreNewSpacePreparer(creator);
        UserDataRestorePreparedNewSpace prepared =
            await service.PrepareAsync(
                Request(
                    fixture.Preview,
                    Descriptor("Pending restore"),
                    spacesParent,
                    "pending-restore"),
                TestContext.Current.CancellationToken);

        UserDataRestoreNewSpaceApplyException exception =
            await Assert.ThrowsAsync<UserDataRestoreNewSpaceApplyException>(() =>
                service.ApplyNewAsync(
                    prepared,
                    TestContext.Current.CancellationToken));

        string targetRoot = Path.Combine(spacesParent, "pending-restore");
        Assert.Equal(
            UserDataRestoreNewSpaceErrorCode.ApplyFailed,
            exception.Code);
        Assert.Equal("database-copy", exception.Phase);
        Assert.Equal("committed", exception.RegistrationState);
        Assert.Contains(
            exception.KnownOwnedPaths,
            path => StringComparer.OrdinalIgnoreCase.Equals(
                path,
                targetRoot));
        Assert.Equal(0, creator.CompleteCalls);
        Assert.True(Directory.Exists(targetRoot));
        Assert.True(File.Exists(
            Path.Combine(targetRoot, "database", "space.db")));
        Assert.True(File.Exists(fixture.Preview.StagedDatabasePath));
    }

    [Fact]
    public async Task Reconfirmation_subset_is_rejected_before_complete()
    {
        using TestDirectory directory = TestDirectory.Create();
        StageFixture fixture = await CreateStageAsync(
            directory,
            includeOriginals: false,
            includeAdditionalReconfirmations: true);
        Assert.True(
            fixture.Preview.Sanitization.RequiresReconfirmation.Length >= 3);
        UserDataRestorePreview subsetPreview = fixture.Preview with
        {
            RequiresReconfirmation = true,
            Sanitization = fixture.Preview.Sanitization with
            {
                RequiresReconfirmation =
                    fixture.Preview.Sanitization.RequiresReconfirmation
                        .Take(1)
                        .ToArray()
            }
        };
        string spacesParent = Path.Combine(directory.Path, "spaces");
        Directory.CreateDirectory(spacesParent);
        var creator = new FakeCreator(conflictDatabase: false);
        var service = new UserDataRestoreNewSpacePreparer(creator);

        UserDataRestorePreparedNewSpace prepared =
            await service.PrepareAsync(
                Request(
                    subsetPreview,
                    Descriptor("Subset inventory"),
                    spacesParent,
                    "subset-inventory"),
                TestContext.Current.CancellationToken);
        Assert.Single(prepared.Reconfirmations);

        UserDataRestoreNewSpaceApplyException exception =
            await Assert.ThrowsAsync<UserDataRestoreNewSpaceApplyException>(() =>
                service.ApplyNewAsync(
                    prepared,
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            UserDataRestoreNewSpaceErrorCode.ApplyFailed,
            exception.Code);
        Assert.Equal("final-identity", exception.Phase);
        Assert.Equal("committed", exception.RegistrationState);
        Assert.Equal(0, creator.CompleteCalls);
        Assert.True(Directory.Exists(
            Path.Combine(spacesParent, "subset-inventory")));
    }

    [Fact]
    public async Task Rebase_triggered_unmarked_queue_is_rejected_before_complete()
    {
        using TestDirectory directory = TestDirectory.Create();
        StageFixture fixture = await CreateStageAsync(
            directory,
            includeOriginals: false,
            includeTriggerableInterruptedProcessing: true);
        string spacesParent = Path.Combine(directory.Path, "spaces");
        Directory.CreateDirectory(spacesParent);
        var creator = new FakeCreator(conflictDatabase: false);
        var service = new UserDataRestoreNewSpacePreparer(creator);
        UserDataRestorePreparedNewSpace prepared =
            await service.PrepareAsync(
                Request(
                    fixture.Preview,
                    Descriptor("Triggered queue"),
                    spacesParent,
                    "triggered-queue"),
                TestContext.Current.CancellationToken);

        UserDataRestoreNewSpaceApplyException exception =
            await Assert.ThrowsAsync<UserDataRestoreNewSpaceApplyException>(() =>
                service.ApplyNewAsync(
                    prepared,
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            UserDataRestoreNewSpaceErrorCode.ApplyFailed,
            exception.Code);
        Assert.Equal("final-identity", exception.Phase);
        Assert.Equal("committed", exception.RegistrationState);
        Assert.Equal(0, creator.CompleteCalls);
        Assert.True(Directory.Exists(
            Path.Combine(spacesParent, "triggered-queue")));
    }

    private static UserDataRestoreNewSpaceRequest Request(
        UserDataRestorePreview preview,
        SpaceDescriptor descriptor,
        string parent,
        string directoryName,
        UserDataRestoreNewSpaceCreationMode mode =
            UserDataRestoreNewSpaceCreationMode.CreateInExistingNamespace) =>
        new(
            preview,
            descriptor,
            parent,
            directoryName,
            mode);

    private static SpaceDescriptor Descriptor(string name) =>
        new(SpaceId.Parse(Guid.NewGuid().ToString("D")), name);

    private static async Task<StageFixture> CreateStageAsync(
        TestDirectory directory,
        bool includeOriginals,
        string originalRootKey = "library",
        bool includeMissingOriginal = false,
        bool includeAdditionalReconfirmations = false,
        bool includeTriggerableInterruptedProcessing = false)
    {
        string sourceRoot = Path.Combine(directory.Path, "source");
        string sourceDatabaseDirectory = Path.Combine(
            sourceRoot,
            SpaceDescriptorContract.DatabaseDirectory);
        string sourceDatabase = Path.Combine(
            sourceDatabaseDirectory,
            "space.db");
        string backupParent = Path.Combine(directory.Path, "backups");
        string restoreParent = Path.Combine(directory.Path, "restore-stage");
        Directory.CreateDirectory(sourceDatabaseDirectory);
        Directory.CreateDirectory(backupParent);
        Directory.CreateDirectory(restoreParent);
        string sourceInbox = Path.Combine(sourceRoot, "inbox");
        string sourceLibrary = Path.Combine(sourceRoot, "library");
        string sourceWork = Path.Combine(sourceRoot, "work");
        Directory.CreateDirectory(sourceInbox);
        Directory.CreateDirectory(sourceLibrary);
        Directory.CreateDirectory(sourceWork);
        byte[] inboxBytes = [1, 2, 3];
        byte[] libraryBytes = [4, 5, 6, 7];
        await File.WriteAllBytesAsync(
            Path.Combine(sourceInbox, "photo.jpg"),
            inboxBytes);
        await File.WriteAllBytesAsync(
            Path.Combine(sourceLibrary, "asset.txt"),
            libraryBytes);
        byte[] preferenceBytes = UiPreferencesDocumentCodec.Serialize(
            new UiPreferencesDocument(
                UiPreferencesSchema.Version,
                UiPreferencesLanguage.English,
                UiPreferencesAppearance.Dark,
                Instant));
        await File.WriteAllBytesAsync(
            Path.Combine(sourceRoot, UiPreferencesContract.RelativeFileName),
            preferenceBytes);
        SpaceId sourceSpaceId = new(Guid.NewGuid());
        byte[] descriptorBytes = SpaceDescriptorCodec.Serialize(
            new SpaceDescriptor(sourceSpaceId, "Backup source"));
        await File.WriteAllBytesAsync(
            Path.Combine(sourceRoot, SpaceDescriptorContract.RelativeFileName),
            descriptorBytes);

        Guid inboxId = Guid.NewGuid();
        Guid operationId = Guid.NewGuid();
        Guid? historicalProcessingJobId =
            includeTriggerableInterruptedProcessing
                ? Guid.NewGuid()
                : null;
        await CreateDatabaseAsync(
            sourceDatabase,
            inboxId,
            operationId,
            sourceInbox,
            sourceLibrary,
            sourceWork,
            inboxBytes,
            includeAdditionalReconfirmations,
            historicalProcessingJobId);

        var backupService = new SqliteUserDataBackupService();
        var selectionList = new List<UserDataBackupOriginalSelection>();
        if (includeOriginals)
        {
            selectionList.AddRange(
            [
                new UserDataBackupOriginalSelection(
                    "inbox",
                    "photo.jpg",
                    "1",
                    inboxBytes.LongLength,
                    Convert.ToHexString(SHA256.HashData(inboxBytes))),
                new UserDataBackupOriginalSelection(
                    originalRootKey,
                    originalRootKey == "data"
                        ? "library/asset.txt"
                        : "asset.txt",
                    "1",
                    libraryBytes.LongLength,
                    Convert.ToHexString(SHA256.HashData(libraryBytes)))
            ]);
        }

        if (includeMissingOriginal)
        {
            selectionList.Add(new UserDataBackupOriginalSelection(
                "work",
                "missing.tmp",
                "1",
                1,
                new string('B', 64)));
        }

        UserDataBackupOriginalSelection[] selections =
            selectionList.ToArray();
        UserDataBackupCreationResult backup =
            await backupService.CreateAsync(
                new UserDataBackupCreateRequest(
                    sourceDatabase,
                    sourceRoot,
                    backupParent,
                    "restore-source",
                    UserDataBackupSourceSpaceState.Assigned,
                    SourceSpaceId: sourceSpaceId.ToString(),
                    ProductVersion: "test-product",
                    AdditionalRoots: [],
                    IncludeOriginals: includeOriginals,
                    OriginalSelections: selections),
                TestContext.Current.CancellationToken);
        UserDataRestorePreview preview =
            await new UserDataRestoreStager(backupService).StageAsync(
                new UserDataRestoreStageRequest(
                    backup.ManifestPath,
                    restoreParent,
                    "staged"),
                TestContext.Current.CancellationToken);
        return new StageFixture(
            preview,
            sourceSpaceId,
            inboxBytes,
            libraryBytes,
            preferenceBytes);
    }

    private static async Task CreateDatabaseAsync(
        string databasePath,
        Guid inboxId,
        Guid operationId,
        string inbox,
        string library,
        string work,
        byte[] inboxBytes,
        bool includeAdditionalReconfirmations,
        Guid? historicalProcessingJobId)
    {
        var options = new DbContextOptionsBuilder<MediaDesktopDbContext>()
            .UseSqlite(new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = false
            }.ToString())
            .Options;
        await using (var context = new MediaDesktopDbContext(options))
        {
            await context.Database.MigrateAsync(
                TestContext.Current.CancellationToken);
        }

        await ExecuteAsync(
            databasePath,
            """
            INSERT INTO app_settings
                (Id, InboxDirectory, LibraryDirectory, WorkDirectory,
                 AutoScanEnabled, page_refresh_enabled, UpdatedAtUtc)
            VALUES
                (1, $inbox, $library, $work, 1, 1, $now)
            """,
            ("$inbox", inbox),
            ("$library", library),
            ("$work", work),
            ("$now", Instant));
        string sourcePath = Path.Combine(inbox, "photo.jpg");
        string sourceSha256 = Convert.ToHexString(
            SHA256.HashData(inboxBytes));
        await ExecuteAsync(
            databasePath,
            """
            INSERT INTO inbox_items
                (id, state, media_kind, actual_filename, grouping_rule,
                 is_retryable, created_at_utc, updated_at_utc)
            VALUES
                ($id, 'ingesting', 'image', 'photo.jpg',
                 'direct', 0, $now, $now)
            """,
            ("$id", inboxId),
            ("$now", Instant));
        await ExecuteAsync(
            databasePath,
            """
            INSERT INTO source_files
                (id, inbox_item_id, normalized_path, active_path_key,
                 filename, extension, size, last_write_time_utc,
                 first_observed_at_utc, stable_observation_count, sha256,
                 is_present, is_primary)
            VALUES
                ($id, $inboxId, $path, $path, 'photo.jpg', '.jpg',
                 $size, $now, $now, 1, $sha, 1, 1)
            """,
            ("$id", Guid.NewGuid()),
            ("$inboxId", inboxId),
            ("$path", sourcePath),
            ("$size", inboxBytes.LongLength),
            ("$now", Instant),
            ("$sha", sourceSha256));
        await ExecuteAsync(
            databasePath,
            """
            INSERT INTO ingest_operations
                (id, inbox_item_id, active_inbox_item_id, stage, disposition,
                 source_path, source_size, source_last_write_time_utc,
                 source_sha256, target_filename, backup_state,
                 cleanup_attempt_count, metadata_snapshot_json,
                 created_at_utc, updated_at_utc)
            VALUES
                ($id, $inboxId, $inboxId, 'staged', 'create',
                 $sourcePath, $size, $now, $sha, 'photo.jpg',
                 'notrequired', 0, '{}', $now, $now)
            """,
            ("$id", operationId),
            ("$inboxId", inboxId),
            ("$sourcePath", sourcePath),
            ("$size", inboxBytes.LongLength),
            ("$now", Instant),
            ("$sha", sourceSha256));

        if (includeAdditionalReconfirmations)
        {
            for (int index = 2; index <= 3; index++)
            {
                Guid extraInboxId = Guid.NewGuid();
                Guid extraOperationId = Guid.NewGuid();
                string filename = $"additional-{index}.jpg";
                string extraSourcePath = Path.Combine(inbox, filename);
                await ExecuteAsync(
                    databasePath,
                    """
                    INSERT INTO inbox_items
                        (id, state, media_kind, actual_filename, grouping_rule,
                         is_retryable, created_at_utc, updated_at_utc)
                    VALUES
                        ($id, 'ingesting', 'image', $filename,
                         'direct', 0, $now, $now)
                    """,
                    ("$id", extraInboxId),
                    ("$filename", filename),
                    ("$now", Instant));
                await ExecuteAsync(
                    databasePath,
                    """
                    INSERT INTO ingest_operations
                        (id, inbox_item_id, active_inbox_item_id, stage,
                         disposition, source_path, source_size,
                         source_last_write_time_utc, source_sha256,
                         target_filename, backup_state, cleanup_attempt_count,
                         metadata_snapshot_json, created_at_utc,
                         updated_at_utc)
                    VALUES
                        ($id, $inboxId, $inboxId, 'staged', 'create',
                         $sourcePath, $size, $now, $sha, $filename,
                         'notrequired', 0, '{}', $now, $now)
                    """,
                    ("$id", extraOperationId),
                    ("$inboxId", extraInboxId),
                    ("$sourcePath", extraSourcePath),
                    ("$size", inboxBytes.LongLength),
                    ("$now", Instant),
                    ("$sha", sourceSha256),
                    ("$filename", filename));
            }
        }

        if (historicalProcessingJobId is Guid jobId)
        {
            Guid processingInboxId = Guid.NewGuid();
            Guid processingPlanId = Guid.NewGuid();
            string filename = "historical-interrupted.mp4";
            await ExecuteAsync(
                databasePath,
                """
                INSERT INTO inbox_items
                    (id, state, media_kind, actual_filename, grouping_rule,
                     required_capability, error_code, is_retryable,
                     created_at_utc, updated_at_utc)
                VALUES
                    ($id, 'processinginterrupted', 'video', $filename,
                     'direct', 'merge-mp4-m4a', 'processing.history', 1,
                     $now, $now)
                """,
                ("$id", processingInboxId),
                ("$filename", filename),
                ("$now", Instant));
            await ExecuteAsync(
                databasePath,
                """
                INSERT INTO processing_plans
                    (id, inbox_item_id, processor_key, processor_version,
                     processor_display_name, capability, output_filename,
                     work_directory_relative_path, step_keys_json,
                     created_at_utc)
                VALUES
                    ($id, $inboxId, 'merge-mp4-m4a', '1', 'Merge',
                     'merge-mp4-m4a', $filename, $workRelative,
                     '[]', $now)
                """,
                ("$id", processingPlanId),
                ("$inboxId", processingInboxId),
                ("$filename", filename),
                ("$workRelative", jobId.ToString("N")),
                ("$now", Instant));
            await ExecuteAsync(
                databasePath,
                """
                INSERT INTO processing_jobs
                    (id, plan_id, inbox_item_id, active_inbox_item_id,
                     attempt, status, progress_percent, is_retryable,
                     error_code, correlation_id, queued_at_utc,
                     started_at_utc, finished_at_utc, updated_at_utc)
                VALUES
                    ($id, $planId, $inboxId, NULL, 1, 'interrupted', 100, 1,
                     'processing.history', $correlationId, $now,
                     $now, $now, $now)
                """,
                ("$id", jobId),
                ("$planId", processingPlanId),
                ("$inboxId", processingInboxId),
                ("$correlationId", Guid.NewGuid().ToString("N")),
                ("$now", Instant));
            await ExecuteAsync(
                databasePath,
                $"""
                CREATE TRIGGER requeue_after_managed_source_rebase
                AFTER UPDATE OF normalized_path, active_path_key, is_present
                    ON source_files
                BEGIN
                    UPDATE processing_jobs
                    SET status = 'queued'
                    WHERE upper(id) = '{jobId.ToString("D").ToUpperInvariant()}';
                    SELECT RAISE(
                        ABORT,
                        'fixture expected the trigger to update exactly one target job')
                    WHERE changes() <> 1;
                END
                """);
        }
    }

    private static async Task ExecuteAsync(
        string databasePath,
        string sql,
        params (string Name, object Value)[] parameters)
    {
        await using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadWrite,
                Pooling = false
            }.ToString());
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach ((string name, object value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync(
            TestContext.Current.CancellationToken);
    }

    private static async Task<string> ScalarStringAsync(
        string databasePath,
        string sql)
    {
        await using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false
            }.ToString());
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToString(
            await command.ExecuteScalarAsync(
                TestContext.Current.CancellationToken),
            System.Globalization.CultureInfo.InvariantCulture)
            ?? throw new InvalidOperationException("The scalar is missing.");
    }

    private static async Task<string?> ScalarNullableStringAsync(
        string databasePath,
        string sql)
    {
        await using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false
            }.ToString());
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        object? value = await command.ExecuteScalarAsync(
            TestContext.Current.CancellationToken);
        return value is null or DBNull
            ? null
            : Convert.ToString(
                value,
                System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task<long> ScalarInt64Async(
        string databasePath,
        string sql)
    {
        await using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false
            }.ToString());
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(
            await command.ExecuteScalarAsync(
                TestContext.Current.CancellationToken),
            System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task<string> ComputeSha256Async(string path)
    {
        await using FileStream stream = File.OpenRead(path);
        return Convert.ToHexString(
            await SHA256.HashDataAsync(
                stream,
                TestContext.Current.CancellationToken));
    }

    private sealed record StageFixture(
        UserDataRestorePreview Preview,
        SpaceId SourceSpaceId,
        byte[] InboxBytes,
        byte[] LibraryBytes,
        byte[] PreferenceBytes);

    /// <summary>
    /// Component fixture only. It creates a tiny throw-away target and never
    /// represents OS ownership, registry authority or a real managed-space grant.
    /// </summary>
    private sealed class FakeCreator(
        bool conflictDatabase,
        bool failOnLeaseDispose = false)
        : IManagedSpaceCreator
    {
        private FakeLease? _lease;

        public int CreateCalls { get; private set; }
        public int BootstrapCalls { get; private set; }
        public int CompleteCalls { get; private set; }
        public Exception? CompleteException { get; set; }

        public ValueTask<IRootClaimLease> CreateManagedAsync(
            SpaceDescriptor descriptor,
            string parentDirectory,
            string directoryName,
            RootWriterBoundary writerBoundary,
            CancellationToken cancellationToken)
        {
            CreateCalls++;
            return new ValueTask<IRootClaimLease>(
                Create(descriptor, parentDirectory, directoryName));
        }

        public ValueTask<IRootClaimLease> BootstrapAndCreateManagedAsync(
            SpaceDescriptor descriptor,
            string parentDirectory,
            string directoryName,
            RootWriterBoundary writerBoundary,
            CancellationToken cancellationToken)
        {
            BootstrapCalls++;
            return new ValueTask<IRootClaimLease>(
                Create(descriptor, parentDirectory, directoryName));
        }

        public ValueTask CompleteInitializationAsync(
            IRootClaimLease lease,
            CancellationToken cancellationToken)
        {
            Assert.Same(_lease, lease);
            CompleteCalls++;
            return CompleteException is null
                ? ValueTask.CompletedTask
                : ValueTask.FromException(CompleteException);
        }

        private FakeLease Create(
            SpaceDescriptor descriptor,
            string parentDirectory,
            string directoryName)
        {
            var targetDescriptor = new SpaceDescriptor(
                new SpaceId(Guid.NewGuid()),
                descriptor.DisplayName);
            string root = Path.Combine(parentDirectory, directoryName);
            Directory.CreateDirectory(root);
            foreach (string role in new[]
                     {
                         SpaceDescriptorContract.DatabaseDirectory,
                         SpaceDescriptorContract.InboxDirectory,
                         SpaceDescriptorContract.LibraryDirectory,
                         SpaceDescriptorContract.WorkDirectory,
                         SpaceDescriptorContract.SoftwareDirectory,
                         SpaceDescriptorContract.CacheDirectory,
                         SpaceDescriptorContract.LogsDirectory
                     })
            {
                Directory.CreateDirectory(Path.Combine(root, role));
            }

            byte[] bytes = SpaceDescriptorCodec.Serialize(targetDescriptor);
            File.WriteAllBytes(
                Path.Combine(
                    root,
                    SpaceDescriptorContract.RelativeFileName),
                bytes);
            if (conflictDatabase)
            {
                File.WriteAllBytes(
                    Path.Combine(
                        root,
                        SpaceDescriptorContract.DatabaseRelativePath),
                    [9]);
            }

            _lease = new FakeLease(
                targetDescriptor,
                root,
                SpaceDescriptorCodec.ComputeRawSha256(bytes),
                failOnLeaseDispose);
            return _lease;
        }
    }

    private sealed class FakeLease(
        SpaceDescriptor descriptor,
        string root,
        string descriptorSha256,
        bool failOnLeaseDispose) : IRootClaimLease
    {
        public SpaceContext Context { get; } = new(
            descriptor,
            new RootIdentitySnapshot(
                new RootIdentity(1, new string('1', 32)),
                root,
                [],
                ancestryVerified: true),
            descriptorSha256);

        public RootClaimLeaseReference Reference { get; } = new(
            Guid.NewGuid(),
            Guid.NewGuid(),
            descriptor.SpaceId,
            new RootIdentity(1, new string('1', 32)));

        public void Dispose()
        {
            if (failOnLeaseDispose)
            {
                throw new IOException("fixture.lease_dispose");
            }
        }

        public ValueTask DisposeAsync() =>
            failOnLeaseDispose
                ? ValueTask.FromException(
                    new IOException("fixture.lease_dispose"))
                : ValueTask.CompletedTask;
    }

    private sealed class AliasingRootIdentityProbe(
        string stagingPath,
        string parentPath) : IRootIdentityProbe
    {
        private const string PhysicalRoot =
            @"\\?\Volume{11111111-1111-1111-1111-111111111111}\fixture";

        public RootIdentityProbeResult Probe(string directoryPath)
        {
            string requested = Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(directoryPath));
            string canonical = StringComparer.OrdinalIgnoreCase.Equals(
                    requested,
                    Path.TrimEndingDirectorySeparator(
                        Path.GetFullPath(stagingPath)))
                ? Path.Combine(PhysicalRoot, "staging")
                : StringComparer.OrdinalIgnoreCase.Equals(
                    requested,
                    Path.TrimEndingDirectorySeparator(
                        Path.GetFullPath(parentPath)))
                    ? Path.Combine(
                        PhysicalRoot,
                        "staging",
                        "aliased-parent")
                    : throw new InvalidOperationException(
                        "Unexpected physical-boundary probe.");
            var snapshot = new RootIdentitySnapshot(
                new RootIdentity(
                    1,
                    canonical.EndsWith(
                        "aliased-parent",
                        StringComparison.Ordinal)
                        ? new string('2', 32)
                        : new string('3', 32)),
                canonical,
                [],
                ancestryVerified: true);
            return new RootIdentityProbeResult(
                new FixedRootIdentityHandle(snapshot));
        }
    }

    private sealed class FixedRootIdentityHandle(
        RootIdentitySnapshot snapshot) : IRootIdentityHandle
    {
        public RootIdentitySnapshot Snapshot { get; } = snapshot;

        public void Dispose()
        {
        }
    }
}
