using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Backup;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Tests.Support;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Backup;

public sealed class SqliteUserDataRelocationRecoveryDatabaseVerifierTests
{
    private static readonly Guid MigrationId =
        Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid MaintenanceEpoch =
        Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid RecoveryEpoch =
        Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly SpaceId SpaceId =
        new(Guid.Parse("44444444-4444-4444-4444-444444444444"));

    [Fact]
    public async Task Matching_source_snapshot_and_target_database_are_reverified()
    {
        using TestDirectory directory = TestDirectory.Create();
        RecoveryFixture fixture = await CreateFixtureAsync(directory.Path);
        var verifier = new SqliteUserDataRelocationRecoveryDatabaseVerifier(
            new SqliteStagedBackupValidator(),
            new SqliteUserDataRestorePathRebaser());
        var use = new FakeRecoveryUse();
        var data = new FakeRecoveryData(
            fixture.SourceDatabase,
            fixture.TargetDatabase,
            fixture.Facts);

        UserDataRelocationRecoveryDatabaseEvidence result =
            await verifier.VerifyAsync(
                use,
                data,
                fixture.Facts,
                TestContext.Current.CancellationToken);

        Assert.Equal(fixture.Facts.SourceDatabaseLength, result.SourceSnapshotLength);
        Assert.Equal(fixture.Facts.SourceDatabaseSha256, result.SourceSnapshotSha256);
        Assert.Equal(fixture.Facts.TargetDatabaseLength, result.TargetDatabaseLength);
        Assert.Equal(fixture.Facts.TargetDatabaseSha256, result.TargetDatabaseSha256);
        Assert.Equal(fixture.Facts.AppliedMigrations, result.AppliedMigrations);
        Assert.True(use.CheckCount > 0);
    }

    [Fact]
    public async Task Changed_target_hash_is_blocked_as_evidence_mismatch()
    {
        using TestDirectory directory = TestDirectory.Create();
        RecoveryFixture fixture = await CreateFixtureAsync(directory.Path);
        var verifier = new SqliteUserDataRelocationRecoveryDatabaseVerifier(
            new SqliteStagedBackupValidator(),
            new SqliteUserDataRestorePathRebaser());
        ManagedSpaceRelocationRecoveryFacts changed = fixture.Facts with
        {
            TargetDatabaseSha256 = new string('B', 64)
        };

        UserDataRelocationDatabaseException exception =
            await Assert.ThrowsAsync<UserDataRelocationDatabaseException>(
                () => verifier.VerifyAsync(
                    new FakeRecoveryUse(),
                    new FakeRecoveryData(
                        fixture.SourceDatabase,
                        fixture.TargetDatabase,
                        fixture.Facts),
                    changed,
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            ManagedSpaceRecoveryErrorCode.EvidenceMismatch,
            exception.Code);
    }

    [Fact]
    public async Task Missing_expected_target_database_is_io_unknown()
    {
        using TestDirectory directory = TestDirectory.Create();
        RecoveryFixture fixture = await CreateFixtureAsync(directory.Path);
        var verifier = new SqliteUserDataRelocationRecoveryDatabaseVerifier(
            new SqliteStagedBackupValidator(),
            new SqliteUserDataRestorePathRebaser());
        string missing = Path.Combine(
            directory.Path,
            "target",
            "database",
            "missing.db");

        UserDataRelocationDatabaseException exception =
            await Assert.ThrowsAsync<UserDataRelocationDatabaseException>(
                () => verifier.VerifyAsync(
                    new FakeRecoveryUse(),
                    new FakeRecoveryData(
                        fixture.SourceDatabase,
                        missing,
                        fixture.Facts),
                    fixture.Facts,
                    TestContext.Current.CancellationToken));

        Assert.Equal(ManagedSpaceRecoveryErrorCode.IoUnknown, exception.Code);
    }

    [Fact]
    public async Task Early_old_source_drained_without_a_checkpoint_snapshot_returns_no_database_evidence()
    {
        using TestDirectory directory = TestDirectory.Create();
        RecoveryFixture fixture = await CreateFixtureAsync(directory.Path);
        ManagedSpaceRelocationRecoveryFacts facts = fixture.Facts with
        {
            Checkpoint = ManagedSpaceRelocationCheckpoint.SourceDrained,
            TargetContext = null,
            InventorySha256 = null,
            SourceDatabaseLength = null,
            SourceDatabaseSha256 = null,
            TargetDatabaseLength = null,
            TargetDatabaseSha256 = null,
            AppliedMigrations = [],
            TransferFacts = null
        };
        facts.Validate();
        var verifier = new SqliteUserDataRelocationRecoveryDatabaseVerifier(
            new SqliteStagedBackupValidator(),
            new SqliteUserDataRestorePathRebaser());
        var use = new FakeRecoveryUse();

        UserDataRelocationRecoveryDatabaseEvidence result =
            await verifier.VerifyAsync(
                use,
                new FakeRecoveryData(null, null, facts),
                facts,
                TestContext.Current.CancellationToken);

        Assert.Null(result.SourceSnapshotLength);
        Assert.Null(result.SourceSnapshotSha256);
        Assert.Null(result.TargetDatabaseLength);
        Assert.Null(result.TargetDatabaseSha256);
        Assert.Empty(result.AppliedMigrations);
        Assert.True(use.CheckCount > 0);
    }

    [Fact]
    public async Task Early_old_source_database_facts_are_rejected_as_checkpoint_evidence()
    {
        using TestDirectory directory = TestDirectory.Create();
        RecoveryFixture fixture = await CreateFixtureAsync(directory.Path);
        ManagedSpaceRelocationRecoveryFacts facts = fixture.Facts with
        {
            Checkpoint = ManagedSpaceRelocationCheckpoint.SourceDrained,
            TargetContext = null,
            TargetDatabaseLength = null,
            TargetDatabaseSha256 = null,
            TransferFacts = null
        };

        ArgumentException exception =
            Assert.Throws<ArgumentException>(() => facts.Validate());

        Assert.Equal(
            ManagedSpaceRecoveryErrorCode.EvidenceMismatch,
            exception.Message);
    }

    [Fact]
    public async Task Early_old_capability_source_path_is_rejected_without_checkpoint_evidence()
    {
        using TestDirectory directory = TestDirectory.Create();
        RecoveryFixture fixture = await CreateFixtureAsync(directory.Path);
        ManagedSpaceRelocationRecoveryFacts facts = fixture.Facts with
        {
            Checkpoint = ManagedSpaceRelocationCheckpoint.SourceDrained,
            TargetContext = null,
            InventorySha256 = null,
            SourceDatabaseLength = null,
            SourceDatabaseSha256 = null,
            TargetDatabaseLength = null,
            TargetDatabaseSha256 = null,
            AppliedMigrations = [],
            TransferFacts = null
        };
        facts.Validate();
        var verifier = new SqliteUserDataRelocationRecoveryDatabaseVerifier(
            new SqliteStagedBackupValidator(),
            new SqliteUserDataRestorePathRebaser());

        UserDataRelocationDatabaseException exception =
            await Assert.ThrowsAsync<UserDataRelocationDatabaseException>(
                () => verifier.VerifyAsync(
                    new FakeRecoveryUse(),
                    new FakeRecoveryData(
                        fixture.SourceDatabase,
                        null,
                        facts),
                    facts,
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            ManagedSpaceRecoveryErrorCode.EvidenceMismatch,
            exception.Code);
    }

    [Fact]
    public async Task Aborted_old_still_requires_an_owned_source_snapshot()
    {
        using TestDirectory directory = TestDirectory.Create();
        RecoveryFixture fixture = await CreateFixtureAsync(directory.Path);
        ManagedSpaceRelocationRecoveryFacts facts = fixture.Facts with
        {
            Checkpoint = ManagedSpaceRelocationCheckpoint.Aborted,
            TargetContext = null,
            TargetDatabaseLength = null,
            TargetDatabaseSha256 = null,
            TransferFacts = null
        };
        facts.Validate();
        var verifier = new SqliteUserDataRelocationRecoveryDatabaseVerifier(
            new SqliteStagedBackupValidator(),
            new SqliteUserDataRestorePathRebaser());

        UserDataRelocationDatabaseException exception =
            await Assert.ThrowsAsync<UserDataRelocationDatabaseException>(
                () => verifier.VerifyAsync(
                    new FakeRecoveryUse(),
                    new FakeRecoveryData(null, null, facts),
                    facts,
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            ManagedSpaceRecoveryErrorCode.EvidenceMismatch,
            exception.Code);
    }

    [Fact]
    public async Task Early_old_capture_creates_an_owned_snapshot_without_modifying_the_source()
    {
        using TestDirectory directory = TestDirectory.Create();
        RecoveryFixture fixture = await CreateFixtureAsync(directory.Path);
        ManagedSpaceRelocationRecoveryFacts facts = fixture.Facts with
        {
            Checkpoint = ManagedSpaceRelocationCheckpoint.SourceDrained,
            TargetContext = null,
            InventorySha256 = null,
            SourceDatabaseLength = null,
            SourceDatabaseSha256 = null,
            TargetDatabaseLength = null,
            TargetDatabaseSha256 = null,
            AppliedMigrations = [],
            TransferFacts = null
        };
        facts.Validate();
        string artifactParent = Path.Combine(
            directory.Path,
            "namespace-artifacts",
            RecoveryEpoch.ToString("N"));
        Directory.CreateDirectory(artifactParent);
        string snapshot = Path.Combine(
            artifactParent,
            "source.snapshot.db");
        var verifier = new SqliteUserDataRelocationRecoveryDatabaseVerifier(
            new SqliteStagedBackupValidator(),
            new SqliteUserDataRestorePathRebaser());
        var use = new FakeRecoveryUse();

        UserDataRelocationRecoverySourceSnapshotEvidence result =
            await verifier.CaptureSourceSnapshotAsync(
                use,
                new FakeRecoveryData(
                    null,
                    null,
                    facts,
                    fixture.SourceDatabase,
                    snapshot),
                TestContext.Current.CancellationToken);

        Assert.True(File.Exists(snapshot));
        Assert.Equal(
            (await IdentityAsync(snapshot)).Length,
            result.Length);
        Assert.Equal(
            (await IdentityAsync(snapshot)).Sha256,
            result.Sha256);
        Assert.Equal(
            fixture.Facts.AppliedMigrations,
            result.AppliedMigrations);
        Assert.Equal(
            fixture.Facts.SourceDatabaseSha256,
            (await IdentityAsync(fixture.SourceDatabase)).Sha256);
        Assert.True(use.CheckCount > 0);
    }

    [Fact]
    public async Task Early_old_capture_cannot_overwrite_the_source_main_database()
    {
        using TestDirectory directory = TestDirectory.Create();
        RecoveryFixture fixture = await CreateFixtureAsync(directory.Path);
        ManagedSpaceRelocationRecoveryFacts facts = fixture.Facts with
        {
            Checkpoint = ManagedSpaceRelocationCheckpoint.SourceDrained,
            TargetContext = null,
            InventorySha256 = null,
            SourceDatabaseLength = null,
            SourceDatabaseSha256 = null,
            TargetDatabaseLength = null,
            TargetDatabaseSha256 = null,
            AppliedMigrations = [],
            TransferFacts = null
        };
        facts.Validate();
        var verifier = new SqliteUserDataRelocationRecoveryDatabaseVerifier(
            new SqliteStagedBackupValidator(),
            new SqliteUserDataRestorePathRebaser());

        UserDataRelocationDatabaseException exception =
            await Assert.ThrowsAsync<UserDataRelocationDatabaseException>(
                () => verifier.CaptureSourceSnapshotAsync(
                    new FakeRecoveryUse(),
                    new FakeRecoveryData(
                        null,
                        null,
                        facts,
                        fixture.SourceDatabase,
                        fixture.SourceDatabase),
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            ManagedSpaceRecoveryErrorCode.EvidenceMismatch,
            exception.Code);
    }

    [Fact]
    public async Task Early_old_capture_requires_a_confirmed_source_host_close()
    {
        using TestDirectory directory = TestDirectory.Create();
        RecoveryFixture fixture = await CreateFixtureAsync(directory.Path);
        ManagedSpaceRelocationRecoveryFacts facts = fixture.Facts with
        {
            Checkpoint = ManagedSpaceRelocationCheckpoint.SourceDrained,
            SourceHostClosed = false,
            TargetContext = null,
            InventorySha256 = null,
            SourceDatabaseLength = null,
            SourceDatabaseSha256 = null,
            TargetDatabaseLength = null,
            TargetDatabaseSha256 = null,
            AppliedMigrations = [],
            TransferFacts = null
        };
        facts.Validate();
        string artifactParent = Path.Combine(
            directory.Path,
            "namespace-artifacts",
            RecoveryEpoch.ToString("N"));
        Directory.CreateDirectory(artifactParent);
        var verifier = new SqliteUserDataRelocationRecoveryDatabaseVerifier(
            new SqliteStagedBackupValidator(),
            new SqliteUserDataRestorePathRebaser());

        UserDataRelocationDatabaseException exception =
            await Assert.ThrowsAsync<UserDataRelocationDatabaseException>(
                () => verifier.CaptureSourceSnapshotAsync(
                    new FakeRecoveryUse(),
                    new FakeRecoveryData(
                        null,
                        null,
                        facts,
                        fixture.SourceDatabase,
                        Path.Combine(
                            artifactParent,
                            "source.snapshot.db")),
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            ManagedSpaceRecoveryErrorCode.EvidenceMismatch,
            exception.Code);
    }

    [Fact]
    public async Task Snapshot_fixed_observes_real_migrations_from_the_existing_owned_snapshot()
    {
        using TestDirectory directory = TestDirectory.Create();
        RecoveryFixture fixture = await CreateFixtureAsync(directory.Path);
        string artifactParent = Path.Combine(
            directory.Path,
            "namespace-artifacts",
            RecoveryEpoch.ToString("N"));
        Directory.CreateDirectory(artifactParent);
        string snapshot = Path.Combine(
            artifactParent,
            "source.snapshot.db");
        await SqliteDatabaseBackupEngine.CaptureAsync(
            fixture.SourceDatabase,
            snapshot,
            TestContext.Current.CancellationToken,
            SqliteOpenMode.ReadOnly);
        (long snapshotLength, string snapshotSha256) =
            await IdentityAsync(snapshot);
        ManagedSpaceRelocationRecoveryFacts facts = fixture.Facts with
        {
            Checkpoint = ManagedSpaceRelocationCheckpoint.SnapshotFixed,
            SourceDatabaseLength = snapshotLength,
            SourceDatabaseSha256 = snapshotSha256,
            TargetDatabaseLength = null,
            TargetDatabaseSha256 = null,
            AppliedMigrations = [],
            TransferFacts = null
        };
        facts.Validate();
        var verifier = new SqliteUserDataRelocationRecoveryDatabaseVerifier(
            new SqliteStagedBackupValidator(),
            new SqliteUserDataRestorePathRebaser());
        var use = new FakeRecoveryUse();

        UserDataRelocationRecoverySourceSnapshotEvidence result =
            await verifier.VerifySourceSnapshotAsync(
                use,
                new FakeRecoveryData(
                    null,
                    null,
                    facts,
                    fixture.SourceDatabase,
                    snapshot),
                snapshotLength,
                snapshotSha256,
                TestContext.Current.CancellationToken);

        Assert.Equal(snapshotLength, result.Length);
        Assert.Equal(
            snapshotSha256,
            result.Sha256);
        Assert.Equal(
            fixture.Facts.AppliedMigrations,
            result.AppliedMigrations);
        Assert.True(use.CheckCount > 0);
    }

    [Fact]
    public async Task Snapshot_fixed_source_observation_does_not_consume_target_database_access()
    {
        using TestDirectory directory = TestDirectory.Create();
        RecoveryFixture fixture = await CreateFixtureAsync(directory.Path);
        string artifactParent = Path.Combine(
            directory.Path,
            "namespace-artifacts",
            RecoveryEpoch.ToString("N"));
        Directory.CreateDirectory(artifactParent);
        string snapshot = Path.Combine(
            artifactParent,
            "source.snapshot.db");
        await SqliteDatabaseBackupEngine.CaptureAsync(
            fixture.SourceDatabase,
            snapshot,
            TestContext.Current.CancellationToken,
            SqliteOpenMode.ReadOnly);
        (long snapshotLength, string snapshotSha256) =
            await IdentityAsync(snapshot);
        ManagedSpaceRelocationRecoveryFacts facts = fixture.Facts with
        {
            Checkpoint = ManagedSpaceRelocationCheckpoint.SnapshotFixed,
            SourceDatabaseLength = snapshotLength,
            SourceDatabaseSha256 = snapshotSha256,
            TargetDatabaseLength = null,
            TargetDatabaseSha256 = null,
            AppliedMigrations = [],
            TransferFacts = null
        };
        facts.Validate();
        var verifier = new SqliteUserDataRelocationRecoveryDatabaseVerifier(
            new SqliteStagedBackupValidator(),
            new SqliteUserDataRestorePathRebaser());

        UserDataRelocationDatabaseException exception =
            await Assert.ThrowsAsync<UserDataRelocationDatabaseException>(
                () => verifier.VerifySourceSnapshotAsync(
                    new FakeRecoveryUse(),
                    new FakeRecoveryData(
                        null,
                        fixture.TargetDatabase,
                        facts,
                        fixture.SourceDatabase,
                        snapshot),
                    snapshotLength,
                    snapshotSha256,
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            ManagedSpaceRecoveryErrorCode.EvidenceMismatch,
            exception.Code);
    }

    [Theory]
    [InlineData("")]
    [InlineData("A")]
    [InlineData("GGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGG")]
    public async Task Snapshot_fixed_rejects_invalid_expected_sha_before_access(
        string expectedSha256)
    {
        using TestDirectory directory = TestDirectory.Create();
        RecoveryFixture fixture = await CreateFixtureAsync(directory.Path);
        ManagedSpaceRelocationRecoveryFacts facts = fixture.Facts with
        {
            Checkpoint = ManagedSpaceRelocationCheckpoint.SnapshotFixed,
            TargetDatabaseLength = null,
            TargetDatabaseSha256 = null,
            AppliedMigrations = [],
            TransferFacts = null
        };
        facts.Validate();
        var verifier = new SqliteUserDataRelocationRecoveryDatabaseVerifier(
            new SqliteStagedBackupValidator(),
            new SqliteUserDataRestorePathRebaser());
        var use = new FakeRecoveryUse();
        long sourceDatabaseLength = fixture.Facts.SourceDatabaseLength
            ?? throw new InvalidOperationException(
                "The fixture requires a source database length.");

        UserDataRelocationDatabaseException exception =
            await Assert.ThrowsAsync<UserDataRelocationDatabaseException>(
                () => verifier.VerifySourceSnapshotAsync(
                    use,
                    new FakeRecoveryData(
                        null,
                        null,
                        facts,
                        fixture.SourceDatabase,
                        fixture.SourceDatabase),
                    sourceDatabaseLength,
                    expectedSha256,
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            ManagedSpaceRecoveryErrorCode.EvidenceMismatch,
            exception.Code);
        Assert.Equal(0, use.CheckCount);
    }

    [Fact]
    public async Task Snapshot_fixed_rebuilds_partial_owned_target_and_preserves_it()
    {
        using TestDirectory directory = TestDirectory.Create();
        RecoveryFixture fixture = await CreateFixtureAsync(directory.Path);
        string artifactParent = Path.Combine(
            directory.Path,
            "namespace-artifacts",
            RecoveryEpoch.ToString("N"));
        Directory.CreateDirectory(artifactParent);
        string snapshot = Path.Combine(
            artifactParent,
            "source.snapshot.db");
        await SqliteDatabaseBackupEngine.CaptureAsync(
            fixture.SourceDatabase,
            snapshot,
            TestContext.Current.CancellationToken,
            SqliteOpenMode.ReadOnly);
        (long snapshotLength, string snapshotSha256) =
            await IdentityAsync(snapshot);
        byte[] partial = [1, 2, 3, 4];
        await File.WriteAllBytesAsync(
            fixture.TargetDatabase,
            partial,
            TestContext.Current.CancellationToken);
        ManagedSpaceRelocationRecoveryFacts facts = fixture.Facts with
        {
            Checkpoint = ManagedSpaceRelocationCheckpoint.SnapshotFixed,
            SourceDatabaseLength = snapshotLength,
            SourceDatabaseSha256 = snapshotSha256,
            TargetDatabaseLength = null,
            TargetDatabaseSha256 = null,
            AppliedMigrations = [],
            TransferFacts = null
        };
        facts.Validate();
        var verifier = new SqliteUserDataRelocationRecoveryDatabaseVerifier(
            new SqliteStagedBackupValidator(),
            new SqliteUserDataRestorePathRebaser());
        var use = new FakeRecoveryUse();

        UserDataRelocationRecoveryTargetResetEvidence result =
            await verifier.ResetTargetFromOwnedSourceSnapshotAsync(
                use,
                new FakeRecoveryData(
                    null,
                    null,
                    facts,
                    fixture.SourceDatabase,
                    snapshot),
                facts,
                TestContext.Current.CancellationToken);

        Assert.True(File.Exists(fixture.TargetDatabase));
        Assert.Equal(
            fixture.Facts.AppliedMigrations,
            result.AppliedMigrations);
        Assert.Equal(
            result.TargetDatabaseLength,
            (await IdentityAsync(fixture.TargetDatabase)).Length);
        Assert.Equal(
            result.TargetDatabaseSha256,
            (await IdentityAsync(fixture.TargetDatabase)).Sha256);
        Assert.NotNull(result.PreviousTargetBackupPath);
        Assert.Equal(
            (long)partial.Length,
            result.PreviousTargetBackupLength);
        Assert.Equal(
            partial,
            await File.ReadAllBytesAsync(
                result.PreviousTargetBackupPath!,
                TestContext.Current.CancellationToken));
        Assert.Equal(
            result.PreviousTargetBackupSha256,
            (await IdentityAsync(
                result.PreviousTargetBackupPath!)).Sha256);
        Assert.True(use.CheckCount > 0);
    }

    [Fact]
    public async Task Target_rebuild_refuses_sidecars_without_mutating_partial_target()
    {
        using TestDirectory directory = TestDirectory.Create();
        RecoveryFixture fixture = await CreateFixtureAsync(directory.Path);
        string artifactParent = Path.Combine(
            directory.Path,
            "namespace-artifacts",
            RecoveryEpoch.ToString("N"));
        Directory.CreateDirectory(artifactParent);
        string snapshot = Path.Combine(
            artifactParent,
            "source.snapshot.db");
        await SqliteDatabaseBackupEngine.CaptureAsync(
            fixture.SourceDatabase,
            snapshot,
            TestContext.Current.CancellationToken,
            SqliteOpenMode.ReadOnly);
        (long snapshotLength, string snapshotSha256) =
            await IdentityAsync(snapshot);
        byte[] partial = [5, 6, 7];
        await File.WriteAllBytesAsync(
            fixture.TargetDatabase,
            partial,
            TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(
            fixture.TargetDatabase + "-journal",
            [8],
            TestContext.Current.CancellationToken);
        ManagedSpaceRelocationRecoveryFacts facts = fixture.Facts with
        {
            Checkpoint = ManagedSpaceRelocationCheckpoint.SnapshotFixed,
            SourceDatabaseLength = snapshotLength,
            SourceDatabaseSha256 = snapshotSha256,
            TargetDatabaseLength = null,
            TargetDatabaseSha256 = null,
            AppliedMigrations = [],
            TransferFacts = null
        };
        facts.Validate();
        var verifier = new SqliteUserDataRelocationRecoveryDatabaseVerifier(
            new SqliteStagedBackupValidator(),
            new SqliteUserDataRestorePathRebaser());

        UserDataRelocationDatabaseException exception =
            await Assert.ThrowsAsync<UserDataRelocationDatabaseException>(
                () => verifier.ResetTargetFromOwnedSourceSnapshotAsync(
                    new FakeRecoveryUse(),
                    new FakeRecoveryData(
                        null,
                        null,
                        facts,
                        fixture.SourceDatabase,
                        snapshot),
                    facts,
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            ManagedSpaceRecoveryErrorCode.IoUnknown,
            exception.Code);
        Assert.Equal(
            partial,
            await File.ReadAllBytesAsync(
                fixture.TargetDatabase,
                TestContext.Current.CancellationToken));
        Assert.True(File.Exists(fixture.TargetDatabase + "-journal"));
    }

    private static async Task<RecoveryFixture> CreateFixtureAsync(
        string directory)
    {
        string sourceRoot = Path.Combine(directory, "source");
        string targetRoot = Path.Combine(directory, "target");
        string sourceDatabase = Path.Combine(
            sourceRoot,
            "database",
            "space.db");
        string targetDatabase = Path.Combine(
            targetRoot,
            "database",
            "space.db");
        Directory.CreateDirectory(Path.GetDirectoryName(sourceDatabase)!);
        Directory.CreateDirectory(Path.GetDirectoryName(targetDatabase)!);
        string[] migrations = await MigrateAsync(sourceDatabase);
        Assert.Equal(
            migrations,
            await MigrateAsync(targetDatabase));
        (long sourceLength, string sourceSha256) =
            await IdentityAsync(sourceDatabase);
        (long targetLength, string targetSha256) =
            await IdentityAsync(targetDatabase);
        SpaceContext source = Context(sourceRoot, 1);
        SpaceContext target = Context(targetRoot, 2);
        var facts = new ManagedSpaceRelocationRecoveryFacts(
            MigrationId: MigrationId,
            SelectedMaintenanceEpoch: MaintenanceEpoch,
            RecoveryEpoch: RecoveryEpoch,
            SpaceId: SpaceId,
            Ownership: ManagedSpaceMaintenanceOwnership.Old,
            Checkpoint: ManagedSpaceRelocationCheckpoint.TargetVerified,
            RegistryGeneration: 7,
            RegistryRawSha256: new string('A', 64),
            SourceContext: source,
            TargetContext: target,
            InventorySha256: new string('A', 64),
            SourceDatabaseLength: sourceLength,
            SourceDatabaseSha256: sourceSha256,
            TargetDatabaseLength: targetLength,
            TargetDatabaseSha256: targetSha256,
            AppliedMigrations: migrations,
            SourceHostClosed: true,
            CheckpointValidated: true,
            PublicationUnknown: false,
            TransferFacts: null,
            Blocks: []);
        return new(sourceDatabase, targetDatabase, facts);
    }

    private static async Task<string[]> MigrateAsync(string path)
    {
        var options = new DbContextOptionsBuilder<MediaDesktopDbContext>()
            .UseSqlite(new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = false
            }.ToString())
            .Options;
        await using var context = new MediaDesktopDbContext(options);
        await context.Database.MigrateAsync(
            TestContext.Current.CancellationToken);
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO app_settings
                (Id, InboxDirectory, LibraryDirectory, WorkDirectory,
                 UpdatedAtUtc)
            VALUES
                (1, {"T:\\recovery\\inbox"}, {"T:\\recovery\\library"},
                 {"T:\\recovery\\work"}, {DateTimeOffset.UtcNow})
            """,
            TestContext.Current.CancellationToken);
        return
        [
            .. await context.Database.GetAppliedMigrationsAsync(
                TestContext.Current.CancellationToken)
        ];
    }

    private static SpaceContext Context(
        string root,
        ulong volumeSerialNumber)
    {
        var descriptor = new SpaceDescriptor(SpaceId, "Recovery");
        return new SpaceContext(
            descriptor,
            new RootIdentitySnapshot(
                new RootIdentity(
                    volumeSerialNumber,
                    volumeSerialNumber.ToString("X32")),
                root,
                ancestorIdentities: [],
                ancestryVerified: false),
            new string('A', 64));
    }

    private static async Task<(long Length, string Sha256)> IdentityAsync(
        string path)
    {
        await using FileStream stream = new(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        return (
            stream.Length,
            Convert.ToHexString(
                await SHA256.HashDataAsync(
                    stream,
                    TestContext.Current.CancellationToken)));
    }

    private sealed record RecoveryFixture(
        string SourceDatabase,
        string TargetDatabase,
        ManagedSpaceRelocationRecoveryFacts Facts);

    private sealed class FakeRecoveryUse : IManagedSpaceRecoveryUse
    {
        public Guid MigrationId =>
            SqliteUserDataRelocationRecoveryDatabaseVerifierTests.MigrationId;
        public Guid RecoveryEpoch =>
            SqliteUserDataRelocationRecoveryDatabaseVerifierTests.RecoveryEpoch;
        public int CheckCount { get; private set; }

        public void EnsureActive() => CheckCount++;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeRecoveryData(
        string? sourceDatabase,
        string? targetDatabase,
        ManagedSpaceRelocationRecoveryFacts facts,
        string? sourceMainDatabase = null,
        string? captureDestination = null)
        : IManagedSpaceRelocationRecoveryData
    {
        public Guid MigrationId =>
            SqliteUserDataRelocationRecoveryDatabaseVerifierTests.MigrationId;
        public Guid RecoveryEpoch =>
            SqliteUserDataRelocationRecoveryDatabaseVerifierTests.RecoveryEpoch;
        public ManagedSpaceMaintenanceOwnership Ownership { get; } =
            facts.Ownership;
        public ManagedSpaceRelocationCheckpoint Checkpoint { get; } =
            facts.Checkpoint;
        public bool SourceHostClosed { get; } =
            facts.SourceHostClosed == true;
        public SpaceContext SourceContext { get; } =
            facts.SourceContext
                ?? throw new ArgumentNullException(nameof(facts));
        public SpaceContext? TargetContext { get; } =
            facts.TargetContext;
        public string SourceMainDatabasePath { get; } =
            sourceMainDatabase ?? sourceDatabase ?? string.Empty;
        public string? OwnedSourceSnapshotPath { get; } =
            captureDestination ?? sourceDatabase;
        public string? OwnedTargetDatabasePath { get; } = targetDatabase;

        public IManagedSpaceRecoveryUse RetainUse() =>
            new FakeRecoveryUse();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
