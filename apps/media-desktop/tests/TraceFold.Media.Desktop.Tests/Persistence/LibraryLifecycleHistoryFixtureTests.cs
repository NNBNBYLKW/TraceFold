using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Software.Launch;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Comics;
using TraceFold.Media.Infrastructure.LibraryLifecycle;
using TraceFold.Media.Infrastructure.Persistence;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Persistence;

public sealed class LibraryLifecycleHistoryFixtureTests
{
    [Fact]
    public async Task D3_package_fixture_uses_production_migrations_and_codec()
    {
        string? target = Environment.GetEnvironmentVariable(
            "TRACEFOLD_D3_LIFECYCLE_FIXTURE_DB");
        string? firstPng = Environment.GetEnvironmentVariable(
            "TRACEFOLD_D3_LIFECYCLE_FIXTURE_FIRST_PNG");
        string? secondPng = Environment.GetEnvironmentVariable(
            "TRACEFOLD_D3_LIFECYCLE_FIXTURE_SECOND_PNG");
        if (string.IsNullOrWhiteSpace(target) ||
            string.IsNullOrWhiteSpace(firstPng) ||
            string.IsNullOrWhiteSpace(secondPng))
        {
            Assert.Skip(
                "D3 fixture database and two PNG paths are required for this packaging fixture.");
        }

        string databasePath = Path.GetFullPath(target);
        string firstPngPath = Path.GetFullPath(firstPng);
        string secondPngPath = Path.GetFullPath(secondPng);
        Assert.False(File.Exists(databasePath));
        Assert.True(File.Exists(firstPngPath));
        Assert.True(File.Exists(secondPngPath));
        Directory.CreateDirectory(
            Path.GetDirectoryName(databasePath)
            ?? throw new InvalidOperationException("Fixture path has no directory."));
        var options = new DbContextOptionsBuilder<MediaDesktopDbContext>()
            .UseSqlite(
                $"Data Source={databasePath};Pooling=False")
            .Options;
        var scope = new LibraryLifecycleHostScope(
            SpaceIdentityState.LegacyUnassigned,
            default,
            Guid.Parse(
                "D3000000-0000-0000-0000-000000000001"));
        Guid withHistoryAssetId = Guid.Parse(
            "D3000000-0000-4000-8000-000000000001");
        Guid emptyHistoryAssetId = Guid.Parse(
            "D3000000-0000-4000-8000-000000000002");
        string displayName = "D3 Same-name Image";
        string firstRelativePath = Path.GetFileName(firstPngPath);
        string secondRelativePath = Path.GetFileName(secondPngPath);
        string root = Path.GetDirectoryName(databasePath)
            ?? throw new InvalidOperationException(
                "Fixture path has no directory.");
        string libraryPath = Path.Combine(root, "library");
        Directory.CreateDirectory(libraryPath);
        long firstLength = new FileInfo(firstPngPath).Length;
        long secondLength = new FileInfo(secondPngPath).Length;
        string firstSha = Convert.ToHexString(
            SHA256.HashData(File.ReadAllBytes(firstPngPath)));
        string secondSha = Convert.ToHexString(
            SHA256.HashData(File.ReadAllBytes(secondPngPath)));
        DateTimeOffset created = DateTimeOffset.Parse(
            "2026-12-05T09:00:00Z");

        try
        {
            await using (MediaDesktopDbContext database =
                new(options))
            {
                await database.Database.MigrateAsync(
                    TestContext.Current.CancellationToken);
                database.MediaAssets.AddRange(
                    new MediaAssetRow
                    {
                        Id = withHistoryAssetId,
                        MediaKind = MediaKind.Image,
                        ActualFilename = firstRelativePath,
                        RelativePath = firstRelativePath,
                        NormalizedRelativePath =
                            firstRelativePath.ToUpperInvariant(),
                        StorageRoot = LibraryStorageRoot.Library,
                        DisplayName = displayName,
                        Size = firstLength,
                        Sha256 = firstSha,
                        MetadataVersion = 1,
                        LifecycleState = LibraryLifecycleState.Active,
                        LifecycleVersion = 24,
                        CreatedAtUtc = created,
                        UpdatedAtUtc = created.AddMinutes(2)
                    },
                    new MediaAssetRow
                    {
                        Id = emptyHistoryAssetId,
                        MediaKind = MediaKind.Image,
                        ActualFilename = secondRelativePath,
                        RelativePath = secondRelativePath,
                        NormalizedRelativePath =
                            secondRelativePath.ToUpperInvariant(),
                        StorageRoot = LibraryStorageRoot.Library,
                        DisplayName = displayName,
                        Size = secondLength,
                        Sha256 = secondSha,
                        MetadataVersion = 1,
                        LifecycleState = LibraryLifecycleState.Active,
                        LifecycleVersion = 1,
                        CreatedAtUtc = created.AddMinutes(1),
                        UpdatedAtUtc = created.AddMinutes(1)
                    });
                await database.SaveChangesAsync(
                    TestContext.Current.CancellationToken);
                for (int ordinal = 1; ordinal <= 23; ordinal++)
                {
                    bool archive = ordinal % 2 == 1;
                    AddOperation(
                        database,
                        scope,
                        withHistoryAssetId,
                        Guid.Parse(
                            $"D4000000-0000-4000-8000-{ordinal:D12}"),
                        archive
                            ? LibraryLifecycleAction.Archive
                            : LibraryLifecycleAction.Restore,
                        archive
                            ? LibraryLifecycleState.Active
                            : LibraryLifecycleState.Archived,
                        archive
                            ? LibraryLifecycleState.Archived
                            : LibraryLifecycleState.Active,
                        firstRelativePath,
                        firstSha,
                        firstLength,
                        expectedLifecycleVersion: ordinal,
                        resultLifecycleVersion: ordinal + 1,
                        recordedAtUtc: created.AddMinutes(ordinal));
                }
                await database.SaveChangesAsync(
                    TestContext.Current.CancellationToken);
            }

            var contexts = new FixedContextFactory(options);
            var store = new EfLibraryLifecycleStore(
                new FixedGrantFactory(
                    scope,
                    root,
                    libraryPath,
                    databasePath),
                contexts,
                new DirectoryComicSourceReader(),
                new UnusedSoftwareLaunchGate());
            var service = new LibraryLifecycleService(store);
            LibraryLifecycleHistoryPage first =
                await service.GetHistoryAsync(
                    withHistoryAssetId,
                    limit: 20,
                    TestContext.Current.CancellationToken);
            Assert.Equal(20, first.Entries.Count);
            Assert.Equal(0, first.InvalidReceiptCount);
            Assert.True(first.HasMore);
            Assert.NotNull(first.NextCursor);
            LibraryLifecycleHistoryPage second =
                await service.GetHistoryAsync(
                    withHistoryAssetId,
                    limit: 20,
                    first.NextCursor,
                    TestContext.Current.CancellationToken);
            Assert.Equal(3, second.Entries.Count);
            Assert.Equal(0, second.InvalidReceiptCount);
            Assert.False(second.HasMore);
            Assert.Null(second.NextCursor);
            Assert.Equal(
                Enumerable.Range(5, 20)
                    .OrderByDescending(value => value),
                first.Entries.Select(entry =>
                    (int)entry.LifecycleVersion));
            Assert.Equal(
                [4, 3, 2],
                second.Entries.Select(entry =>
                    (int)entry.LifecycleVersion));

            await using (MediaDesktopDbContext verify =
                new(options))
            {
                Assert.Equal(
                    2,
                    await verify.MediaAssets.CountAsync(
                        TestContext.Current.CancellationToken));
                Assert.Equal(
                    23,
                    await verify.LibraryLifecycleOperations.CountAsync(
                        operation =>
                            operation.AssetId == withHistoryAssetId,
                        TestContext.Current.CancellationToken));
                Assert.Equal(
                    0,
                    await verify.LibraryLifecycleOperations.CountAsync(
                        operation =>
                            operation.AssetId == emptyHistoryAssetId,
                        TestContext.Current.CancellationToken));
                Assert.Equal(
                    2,
                    await verify.MediaAssets.CountAsync(
                        asset =>
                            asset.DisplayName == displayName,
                        TestContext.Current.CancellationToken));
            }

            await using (var connection = new SqliteConnection(
                $"Data Source={databasePath};Mode=ReadOnly;Pooling=False"))
            {
                await connection.OpenAsync(
                    TestContext.Current.CancellationToken);
                using SqliteCommand command = connection.CreateCommand();
                command.CommandText =
                    """
                    SELECT recorded_at_utc
                    FROM library_lifecycle_operations
                    ORDER BY operation_id DESC
                    LIMIT 1;
                    """;
                string stored = Assert.IsType<string>(
                    await command.ExecuteScalarAsync(
                        TestContext.Current.CancellationToken));
                Assert.Matches(
                    @"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}(?:\.\d{1,7})?[+-]\d{2}:\d{2}$",
                    stored);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
        }
    }

    [Fact]
    public async Task Prepared_package_history_reads_20_plus_3_without_invalid_receipts()
    {
        string? databasePath = Environment.GetEnvironmentVariable(
            "TRACEFOLD_D3_PREPARED_DB");
        string? libraryPath = Environment.GetEnvironmentVariable(
            "TRACEFOLD_D3_PREPARED_LIBRARY");
        if (string.IsNullOrWhiteSpace(databasePath) ||
            string.IsNullOrWhiteSpace(libraryPath))
        {
            Assert.Skip(
                "TRACEFOLD_D3_PREPARED_DB and TRACEFOLD_D3_PREPARED_LIBRARY are required.");
        }

        databasePath = Path.GetFullPath(databasePath);
        libraryPath = Path.GetFullPath(libraryPath);
        var options = new DbContextOptionsBuilder<MediaDesktopDbContext>()
            .UseSqlite(
                $"Data Source={databasePath};Mode=ReadOnly;Pooling=False")
            .Options;
        var contexts = new FixedContextFactory(options);
        var scope = new LibraryLifecycleHostScope(
            SpaceIdentityState.LegacyUnassigned,
            default,
            Guid.Parse(
                "D3000000-0000-0000-0000-000000000001"));
        Guid withHistoryAssetId = Guid.Parse(
            "D3000000-0000-4000-8000-000000000001");
        Guid emptyHistoryAssetId = Guid.Parse(
            "D3000000-0000-4000-8000-000000000002");
        var store = new EfLibraryLifecycleStore(
            new FixedGrantFactory(
                scope,
                Path.GetDirectoryName(databasePath)
                    ?? throw new InvalidOperationException(
                        "Fixture database has no parent."),
                libraryPath,
                databasePath),
            contexts,
            new DirectoryComicSourceReader(),
            new UnusedSoftwareLaunchGate());
        var service = new LibraryLifecycleService(store);

        LibraryLifecycleHistoryPage first =
            await service.GetHistoryAsync(
                withHistoryAssetId,
                limit: 20,
                TestContext.Current.CancellationToken);
        Assert.Equal(20, first.Entries.Count);
        Assert.Equal(0, first.InvalidReceiptCount);
        Assert.True(first.HasMore);
        Assert.NotNull(first.NextCursor);
        LibraryLifecycleHistoryPage second =
            await service.GetHistoryAsync(
                withHistoryAssetId,
                limit: 20,
                first.NextCursor,
                TestContext.Current.CancellationToken);
        Assert.Equal(3, second.Entries.Count);
        Assert.Equal(0, second.InvalidReceiptCount);
        Assert.False(second.HasMore);
        Assert.Null(second.NextCursor);
        Assert.Equal(
            Enumerable.Range(5, 20)
                .OrderByDescending(value => value),
            first.Entries.Select(entry =>
                (int)entry.LifecycleVersion));
        Assert.Equal(
            [4, 3, 2],
            second.Entries.Select(entry =>
                (int)entry.LifecycleVersion));
        LibraryLifecycleHistoryPage empty =
            await service.GetHistoryAsync(
                emptyHistoryAssetId,
                limit: 20,
                TestContext.Current.CancellationToken);
        Assert.Empty(empty.Entries);
        Assert.Equal(0, empty.InvalidReceiptCount);
        Assert.False(empty.HasMore);

        await using var connection = new SqliteConnection(
            $"Data Source={databasePath};Mode=ReadOnly;Pooling=False");
        await connection.OpenAsync(
            TestContext.Current.CancellationToken);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT COUNT(*)
            FROM library_lifecycle_operations
            WHERE instr(recorded_at_utc, 'T') <> 0;
            """;
        Assert.Equal(
            0L,
            Assert.IsType<long>(
                await command.ExecuteScalarAsync(
                    TestContext.Current.CancellationToken)));
    }

    private static void AddOperation(
        MediaDesktopDbContext database,
        LibraryLifecycleHostScope scope,
        Guid assetId,
        Guid operationId,
        LibraryLifecycleAction action,
        LibraryLifecycleState fromState,
        LibraryLifecycleState toState,
        string relativePath,
        string sha256,
        long contentLength,
        long expectedLifecycleVersion,
        long resultLifecycleVersion,
        DateTimeOffset recordedAtUtc)
    {
        var content = new LibraryLifecycleContentIdentity(
            MediaKind.Image,
            LibraryAssetEntryKind.File,
            sha256,
            contentLength);
        var request = new LibraryLifecycleRequest(
            scope,
            operationId,
            assetId,
            action,
            ExpectedMetadataVersion: 1,
            ExpectedLifecycleVersion:
                expectedLifecycleVersion);
        var binding = new LibraryLifecycleBinding(
            scope,
            assetId,
            MetadataVersion: 1,
            LifecycleVersion: expectedLifecycleVersion,
            Content: content,
            NormalizedRelativePath: relativePath);
        var preview = new LibraryLifecyclePreview(
            request,
            binding,
            fromState,
            toState);
        LibraryLifecycleBinding result = binding with
        {
            LifecycleVersion = resultLifecycleVersion
        };
        EncodedLibraryLifecycleOperation encoded =
            LibraryLifecycleOperationCodec.Encode(preview, result);
        database.LibraryLifecycleOperations.Add(
            new LibraryLifecycleOperationRow
            {
                OperationId = operationId,
                AssetId = assetId,
                PayloadVersion =
                    LibraryLifecycleOperationCodec.CurrentPayloadVersion,
                IntentJson = encoded.IntentJson,
                ResultJson = encoded.ResultJson,
                RecordedAtUtc = recordedAtUtc
            });
    }

    private sealed class FixedGrantFactory(
        LibraryLifecycleHostScope scope,
        string dataRootPath,
        string libraryPath,
        string databasePath)
        : ILibraryLifecycleHostGrantFactory
    {
        private readonly RootIdentitySnapshot _dataRoot =
            Identity(dataRootPath, 'A');
        private readonly RootIdentitySnapshot _libraryRoot =
            Identity(libraryPath, 'B');

        public ValueTask<ILibraryLifecycleHostGrant> AcquireAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult<ILibraryLifecycleHostGrant>(
                new FixedGrant(
                    scope,
                    _dataRoot,
                    _libraryRoot,
                    databasePath));
        }

        private static RootIdentitySnapshot Identity(
            string path,
            char fileIdCharacter) =>
            new(
                new RootIdentity(
                    1,
                    new string(fileIdCharacter, 32)),
                path,
                [],
                ancestryVerified: true);
    }

    private sealed class FixedContextFactory(
        DbContextOptions<MediaDesktopDbContext> options)
        : IDbContextFactory<MediaDesktopDbContext>
    {
        public MediaDesktopDbContext CreateDbContext() =>
            new(options);

        public Task<MediaDesktopDbContext> CreateDbContextAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new MediaDesktopDbContext(options));
        }
    }

    private sealed class FixedGrant(
        LibraryLifecycleHostScope scope,
        RootIdentitySnapshot dataRoot,
        RootIdentitySnapshot libraryRoot,
        string databasePath)
        : ILibraryLifecycleHostGrant
    {
        private bool _disposed;

        public LibraryLifecycleHostScope Scope { get; } = scope;
        public RootIdentitySnapshot DataRoot { get; } = dataRoot;
        public RootIdentitySnapshot? LibraryRoot { get; } = libraryRoot;
        public string DatabasePath { get; } = databasePath;

        public void EnsureActive()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
        }

        public ValueTask<LibraryLifecycleMutationUseResult>
            TryAcquireMutationAsync(
                Guid assetId,
                string normalizedRelativePath,
                CancellationToken cancellationToken) =>
            ValueTask.FromResult(
                new LibraryLifecycleMutationUseResult(
                    LibraryLifecycleStatus.Pending,
                    null,
                    []));

        public ValueTask DisposeAsync()
        {
            _disposed = true;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class UnusedSoftwareLaunchGate
        : ISoftwareLaunchAdmissionGate
    {
        public ISoftwareLaunchStartupAdmissionLease BeginStartup(
            SoftwareLaunchAdmissionRequest request,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ISoftwareLaunchAdmissionLease BeginAttempt(
            SoftwareLaunchLedgerIntent intent,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ISoftwareLaunchMaintenanceLease>
            SealForMaintenanceAsync(
                CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<SoftwareLaunchAdmissionSealObservation>
            SealForShutdownAsync(
                CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
