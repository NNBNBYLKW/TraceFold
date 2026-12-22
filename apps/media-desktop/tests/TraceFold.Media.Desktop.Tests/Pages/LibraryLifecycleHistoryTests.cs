using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.UI.Xaml.Media;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Preview;
using TraceFold.Media.Application.Software.Launch;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Desktop.Tests.Support;
using TraceFold.Media.Infrastructure.Comics;
using TraceFold.Media.Infrastructure.LibraryLifecycle;
using TraceFold.Media.Infrastructure.Persistence;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Pages;

public sealed class LibraryLifecycleHistoryTests
{
    [Fact]
    public async Task Collapsing_history_during_older_page_read_does_not_append_stale_rows()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        Guid assetId = Guid.Parse(
            "11111111-2222-4333-8444-555555555555");
        LibraryAssetDetailsDto details =
            ImageDetails(assetId, "sample.png");
        var history = new PagedBlockingHistoryService(assetId);
        LibraryInspectorViewModel inspector = CreateInspector(
            history,
            details);
        Assert.True(await inspector.TryLoadAsync(
            details,
            cancellationToken));
        await inspector.ToggleLifecycleHistoryCommand.ExecuteAsync(null);
        Assert.True(inspector.HasMoreLifecycleHistory);
        Assert.Single(inspector.LifecycleHistoryRows);

        Task loading = inspector.LoadMoreLifecycleHistoryCommand
            .ExecuteAsync(null);
        await history.OlderStarted.Task.WaitAsync(cancellationToken);
        await inspector.ToggleLifecycleHistoryCommand.ExecuteAsync(null);
        history.ReleaseOlder.TrySetResult();
        await loading.WaitAsync(cancellationToken);

        Assert.False(inspector.IsLifecycleHistoryExpanded);
        Assert.False(inspector.IsLifecycleHistoryLoading);
        Assert.Single(inspector.LifecycleHistoryRows);
        Assert.True(inspector.HasMoreLifecycleHistory);
        Assert.Equal(1, history.OlderReadCount);
    }

    [Fact]
    public async Task Empty_text_primary_key_consumes_cursor_without_hiding_older_rows()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        DirectoryInfo root = Directory.CreateTempSubdirectory(
            "tracefold-library-lifecycle-empty-key-");
        try
        {
            string libraryPath = Path.Combine(root.FullName, "library");
            Directory.CreateDirectory(libraryPath);
            string databasePath = Path.Combine(root.FullName, "space.db");
            var options =
                new DbContextOptionsBuilder<MediaDesktopDbContext>()
                    .UseSqlite(
                        $"Data Source={databasePath};Pooling=False")
                    .Options;
            var contexts = new FixedContextFactory(options);
            Guid assetId = Guid.Parse(
                "91919191-2222-4333-8444-555555555555");
            var scope = new LibraryLifecycleHostScope(
                SpaceIdentityState.LegacyUnassigned,
                default,
                Guid.NewGuid());
            DateTimeOffset older =
                DateTimeOffset.Parse("2026-12-05T00:00:00Z");
            await using (MediaDesktopDbContext database =
                await contexts.CreateDbContextAsync(
                    cancellationToken))
            {
                await database.Database.MigrateAsync(
                    cancellationToken);
                AddEncodedOperation(
                    database,
                    scope,
                    assetId,
                    Guid.Parse(
                        "70000000-0000-0000-0000-000000000001"),
                    older,
                    fromVersion: 1);
                await database.SaveChangesAsync(cancellationToken);
                int inserted =
                    await database.Database.ExecuteSqlRawAsync(
                        """
                        INSERT INTO library_lifecycle_operations
                            (operation_id, asset_id, payload_version,
                             intent_json, result_json, recorded_at_utc)
                        VALUES
                            ('', {0}, 1, '{{}}', '{{}}',
                             '2026-12-05 00:01:00.0000000+00:00')
                        """,
                        [assetId.ToString("D").ToUpperInvariant()]);
                Assert.Equal(1, inserted);
            }

            var store = new EfLibraryLifecycleStore(
                new FixedGrantFactory(
                    scope,
                    root.FullName,
                    libraryPath,
                    databasePath),
                contexts,
                new DirectoryComicSourceReader(),
                new UnusedSoftwareLaunchGate());
            var service = new LibraryLifecycleService(store);
            LibraryLifecycleHistoryPage first =
                await service.GetHistoryAsync(
                    assetId,
                    limit: 1,
                    cancellationToken);
            Assert.Empty(first.Entries);
            Assert.Equal(1, first.InvalidReceiptCount);
            Assert.True(first.HasMore);
            Assert.NotNull(first.NextCursor);
            Assert.Equal(
                string.Empty,
                first.NextCursor.OperationIdText);

            LibraryLifecycleHistoryPage second =
                await service.GetHistoryAsync(
                    assetId,
                    limit: 1,
                    first.NextCursor,
                    cancellationToken);
            Assert.Equal(
                Guid.Parse(
                    "70000000-0000-0000-0000-000000000001"),
                Assert.Single(second.Entries).OperationId);
            Assert.False(second.HasMore);
            Assert.Null(second.NextCursor);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (root.Exists)
            {
                root.Delete(recursive: true);
            }
        }
    }

    [Fact]
    public async Task Real_codec_pagination_reaches_past_full_bad_pages_and_isolates_same_name_asset()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        DirectoryInfo root = Directory.CreateTempSubdirectory(
            "tracefold-library-lifecycle-codec-pages-");
        try
        {
            string libraryPath = Path.Combine(root.FullName, "library");
            Directory.CreateDirectory(libraryPath);
            string databasePath = Path.Combine(root.FullName, "space.db");
            var options =
                new DbContextOptionsBuilder<MediaDesktopDbContext>()
                    .UseSqlite(
                        $"Data Source={databasePath};Pooling=False")
                    .Options;
            var contexts = new FixedContextFactory(options);
            Guid firstAssetId = Guid.Parse(
                "11111111-2222-4333-8444-555555555555");
            Guid sameNameAssetId = Guid.Parse(
                "66666666-7777-4888-8999-AAAAAAAAAAAA");
            var scope = new LibraryLifecycleHostScope(
                SpaceIdentityState.LegacyUnassigned,
                default,
                Guid.Parse(
                    "BBBBBBBB-CCCC-4DDD-8EEE-FFFFFFFFFFFF"));
            DateTimeOffset baseTime =
                DateTimeOffset.Parse("2026-12-05T00:00:00Z");
            Guid newestValidId = Guid.Parse(
                "70000000-0000-0000-0000-000000000071");
            Guid firstBadId = Guid.Parse(
                "70000000-0000-0000-0000-000000000073");
            Guid secondBadId = Guid.Parse(
                "70000000-0000-0000-0000-000000000074");
            Guid thirdBadId = Guid.Parse(
                "70000000-0000-0000-0000-000000000077");
            Guid olderValidId = Guid.Parse(
                "70000000-0000-0000-0000-000000000075");
            Guid invalidTimeId = Guid.Parse(
                "70000000-0000-0000-0000-000000000072");
            Guid secondInvalidTimeId = Guid.Parse(
                "70000000-0000-0000-0000-000000000070");
            Guid thirdInvalidTimeId = Guid.Parse(
                "70000000-0000-0000-0000-000000000069");
            Guid sameNameOtherId = Guid.Parse(
                "70000000-0000-0000-0000-000000000076");
            const string sharedRelativePath = "sample.png";
            await using (MediaDesktopDbContext database =
                await contexts.CreateDbContextAsync(cancellationToken))
            {
                await database.Database.MigrateAsync(cancellationToken);
                AddEncodedOperation(
                    database,
                    scope,
                    firstAssetId,
                    newestValidId,
                    baseTime.AddMinutes(10),
                    fromVersion: 1,
                    relativePath: sharedRelativePath);
                foreach ((Guid operationId, int minute) in new[]
                {
                    (firstBadId, 9),
                    (secondBadId, 8),
                    (thirdBadId, 7)
                })
                {
                    database.LibraryLifecycleOperations.Add(
                        new LibraryLifecycleOperationRow
                        {
                            OperationId = operationId,
                            AssetId = firstAssetId,
                            PayloadVersion =
                                LibraryLifecycleOperationCodec
                                    .CurrentPayloadVersion,
                            IntentJson = "{}",
                            ResultJson = "{}",
                            RecordedAtUtc = baseTime.AddMinutes(minute)
                        });
                }
                AddEncodedOperation(
                    database,
                    scope,
                    firstAssetId,
                    olderValidId,
                    baseTime.AddMinutes(6),
                    fromVersion: 1,
                    relativePath: sharedRelativePath);
                AddEncodedOperation(
                    database,
                    scope,
                    firstAssetId,
                    invalidTimeId,
                    baseTime.AddMinutes(5),
                    fromVersion: 1,
                    relativePath: sharedRelativePath);
                AddEncodedOperation(
                    database,
                    scope,
                    firstAssetId,
                    secondInvalidTimeId,
                    baseTime.AddMinutes(4),
                    fromVersion: 1,
                    relativePath: sharedRelativePath);
                AddEncodedOperation(
                    database,
                    scope,
                    firstAssetId,
                    thirdInvalidTimeId,
                    baseTime.AddMinutes(3),
                    fromVersion: 1,
                    relativePath: sharedRelativePath);
                AddEncodedOperation(
                    database,
                    scope,
                    sameNameAssetId,
                    sameNameOtherId,
                    baseTime.AddMinutes(20),
                    fromVersion: 1,
                    relativePath: sharedRelativePath);
                await database.SaveChangesAsync(cancellationToken);
                int invalidTimeUpdates =
                    await database.Database.ExecuteSqlRawAsync(
                        """
                        UPDATE library_lifecycle_operations
                        SET recorded_at_utc = 'not-a-timestamp'
                        WHERE operation_id IN ({0}, {1}, {2})
                        """,
                        [
                            invalidTimeId.ToString("D").ToUpperInvariant(),
                            secondInvalidTimeId.ToString("D").ToUpperInvariant(),
                            thirdInvalidTimeId.ToString("D").ToUpperInvariant()
                        ]);
                Assert.Equal(3, invalidTimeUpdates);
            }

            var store = new EfLibraryLifecycleStore(
                new FixedGrantFactory(
                    scope,
                    root.FullName,
                    libraryPath,
                    databasePath),
                contexts,
                new DirectoryComicSourceReader(),
                new UnusedSoftwareLaunchGate());
            var service = new LibraryLifecycleService(store);

            LibraryLifecycleHistoryPage first =
                await service.GetHistoryAsync(
                    firstAssetId,
                    limit: 2,
                    cancellationToken);
            Assert.Equal(
                [newestValidId],
                first.Entries.Select(entry => entry.OperationId));
            Assert.Equal(1, first.InvalidReceiptCount);
            Assert.True(first.HasMore);
            Assert.NotNull(first.NextCursor);
            Assert.Equal(
                firstBadId,
                Guid.Parse(first.NextCursor.OperationIdText));
            Assert.Equal(
                baseTime.AddMinutes(9).UtcTicks,
                first.NextCursor.NormalizedRecordedAtUtcTicks);

            LibraryLifecycleHistoryPage second =
                await service.GetHistoryAsync(
                    firstAssetId,
                    limit: 2,
                    first.NextCursor,
                    cancellationToken);
            Assert.Empty(second.Entries);
            Assert.Equal(2, second.InvalidReceiptCount);
            Assert.True(second.HasMore);
            Assert.NotNull(second.NextCursor);
            Assert.Equal(
                thirdBadId,
                Guid.Parse(second.NextCursor.OperationIdText));
            Assert.Equal(
                baseTime.AddMinutes(7).UtcTicks,
                second.NextCursor.NormalizedRecordedAtUtcTicks);

            LibraryLifecycleHistoryPage third =
                await service.GetHistoryAsync(
                    firstAssetId,
                    limit: 2,
                    second.NextCursor,
                    cancellationToken);
            Assert.Equal(
                [olderValidId],
                third.Entries.Select(entry => entry.OperationId));
            Assert.Equal(1, third.InvalidReceiptCount);
            Assert.True(third.HasMore);
            Assert.NotNull(third.NextCursor);
            Assert.Equal(
                invalidTimeId,
                Guid.Parse(third.NextCursor.OperationIdText));
            Assert.Null(
                third.NextCursor.NormalizedRecordedAtUtcTicks);

            LibraryLifecycleHistoryPage fourth =
                await service.GetHistoryAsync(
                    firstAssetId,
                    limit: 2,
                    third.NextCursor,
                    cancellationToken);
            Assert.Empty(fourth.Entries);
            Assert.Equal(2, fourth.InvalidReceiptCount);
            Assert.False(fourth.HasMore);
            Assert.Null(fourth.NextCursor);
            Assert.DoesNotContain(
                sameNameOtherId,
                first.Entries
                    .Concat(second.Entries)
                    .Concat(third.Entries)
                    .Concat(fourth.Entries)
                    .Select(entry => entry.OperationId));

            LibraryLifecycleHistoryPage sameNameOther =
                await service.GetHistoryAsync(
                    sameNameAssetId,
                    limit: 2,
                    cancellationToken);
            Assert.Equal(
                [sameNameOtherId],
                sameNameOther.Entries.Select(
                    entry => entry.OperationId));
            Assert.Equal(0, sameNameOther.InvalidReceiptCount);
            Assert.False(sameNameOther.HasMore);
            Assert.Null(sameNameOther.NextCursor);
            Assert.NotEqual(
                firstAssetId,
                sameNameAssetId);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (root.Exists)
            {
                root.Delete(recursive: true);
            }
        }
    }

    [Fact]
    public async Task Selecting_another_asset_discards_a_late_history_result()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        Guid firstAssetId = Guid.Parse(
            "11111111-2222-4333-8444-555555555555");
        Guid secondAssetId = Guid.Parse(
            "66666666-7777-4888-8999-AAAAAAAAAAAA");
        LibraryAssetDetailsDto details =
            ImageDetails(firstAssetId, "sample.png");
        var history = new BlockingHistoryService();
        LibraryInspectorViewModel inspector = CreateInspector(
            history,
            details);
        Assert.True(await inspector.TryLoadAsync(
            details,
            cancellationToken));

        Task loading = inspector.ToggleLifecycleHistoryCommand
            .ExecuteAsync(null);
        await history.Started.Task.WaitAsync(cancellationToken);
        inspector.SetCurrentSelectionAssetId(secondAssetId);
        history.Release.TrySetResult();
        await loading.WaitAsync(cancellationToken);

        Assert.Empty(inspector.LifecycleHistoryRows);
        Assert.False(inspector.IsLifecycleHistoryExpanded);
        Assert.False(inspector.IsLifecycleHistoryLoading);
        Assert.False(inspector.HasLoadedLifecycleHistory);
        Assert.Equal(
            string.Empty,
            inspector.LifecycleHistoryStatusMessage);
    }

    [Fact]
    public async Task Inspector_reads_real_sqlite_history_with_utc_order_and_stale_guard()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        DirectoryInfo root = Directory.CreateTempSubdirectory(
            "tracefold-library-lifecycle-history-");
        try
        {
            string libraryPath = Path.Combine(root.FullName, "library");
            Directory.CreateDirectory(libraryPath);
            string databasePath = Path.Combine(root.FullName, "space.db");
            var options =
                new DbContextOptionsBuilder<MediaDesktopDbContext>()
                    .UseSqlite(
                        $"Data Source={databasePath};Pooling=False")
                    .Options;
            var contexts = new FixedContextFactory(options);
            await using (MediaDesktopDbContext database =
                await contexts.CreateDbContextAsync(cancellationToken))
            {
                await database.Database.MigrateAsync(cancellationToken);
            }

            Guid firstAssetId = Guid.Parse(
                "11111111-2222-4333-8444-555555555555");
            Guid otherAssetId = Guid.Parse(
                "66666666-7777-4888-8999-AAAAAAAAAAAA");
            Guid allBadAssetId = Guid.Parse(
                "22222222-3333-4444-8555-666666666666");
            var scope = new LibraryLifecycleHostScope(
                SpaceIdentityState.LegacyUnassigned,
                default,
                Guid.Parse(
                    "BBBBBBBB-CCCC-4DDD-8EEE-FFFFFFFFFFFF"));
            DateTimeOffset baseTime =
                DateTimeOffset.Parse("2026-12-05T00:00:00Z");
            Guid newestValidId = Guid.Empty;
            await using (MediaDesktopDbContext database =
                await contexts.CreateDbContextAsync(cancellationToken))
            {
                for (int index = 0; index < 20; index++)
                {
                    Guid operationId = Guid.Parse(
                        $"70000000-0000-0000-0000-{index + 1:D12}");
                    if (index == 19)
                    {
                        newestValidId = operationId;
                    }
                    DateTimeOffset recordedAtUtc = index switch
                    {
                        18 => new DateTimeOffset(
                            2026,
                            12,
                            5,
                            2,
                            18,
                            0,
                            TimeSpan.FromHours(2)),
                        17 => baseTime.AddMinutes(18),
                        _ => baseTime.AddMinutes(index)
                    };
                    AddEncodedOperation(
                        database,
                        scope,
                        firstAssetId,
                        operationId,
                        recordedAtUtc,
                        fromVersion: index + 1);
                }
                database.LibraryLifecycleOperations.Add(
                    new LibraryLifecycleOperationRow
                    {
                        OperationId = Guid.Parse(
                            "70000000-0000-0000-0000-000000000099"),
                        AssetId = firstAssetId,
                        PayloadVersion = LibraryLifecycleOperationCodec
                            .CurrentPayloadVersion,
                        IntentJson = "{}",
                        ResultJson = "{}",
                        RecordedAtUtc = baseTime.AddMinutes(30)
                    });
                AddEncodedOperation(
                    database,
                    scope,
                    otherAssetId,
                    Guid.Parse(
                        "70000000-0000-0000-0000-000000000100"),
                    baseTime.AddMinutes(40),
                    fromVersion: 1,
                    relativePath: "other.png");
                for (int index = 0; index < 3; index++)
                {
                    database.LibraryLifecycleOperations.Add(
                        new LibraryLifecycleOperationRow
                        {
                            OperationId = Guid.Parse(
                                $"71000000-0000-0000-0000-{index + 1:D12}"),
                            AssetId = allBadAssetId,
                            PayloadVersion = LibraryLifecycleOperationCodec
                                .CurrentPayloadVersion,
                            IntentJson = "{}",
                            ResultJson = "{}",
                            RecordedAtUtc = baseTime.AddMinutes(10 - index)
                        });
                }
                await database.SaveChangesAsync(cancellationToken);
            }

            var grantFactory = new FixedGrantFactory(
                scope,
                root.FullName,
                libraryPath,
                databasePath);
            var store = new EfLibraryLifecycleStore(
                grantFactory,
                contexts,
                new DirectoryComicSourceReader(),
                new UnusedSoftwareLaunchGate());
            var service = new LibraryLifecycleService(store);
            LibraryLifecycleHistoryPage firstBadThenGood =
                await service.GetHistoryAsync(
                    firstAssetId,
                    limit: 1,
                    cancellationToken);
            Assert.Empty(firstBadThenGood.Entries);
            Assert.Equal(1, firstBadThenGood.InvalidReceiptCount);
            Assert.True(firstBadThenGood.HasMore);
            Assert.NotNull(firstBadThenGood.NextCursor);

            LibraryLifecycleHistoryPage allBadPrefix =
                await service.GetHistoryAsync(
                    allBadAssetId,
                    limit: 2,
                    cancellationToken);
            Assert.Empty(allBadPrefix.Entries);
            Assert.Equal(2, allBadPrefix.InvalidReceiptCount);
            Assert.True(allBadPrefix.HasMore);
            Assert.NotNull(allBadPrefix.NextCursor);
            LibraryLifecycleHistoryPage allBadRemainder =
                await service.GetHistoryAsync(
                    allBadAssetId,
                    limit: 2,
                    allBadPrefix.NextCursor,
                    cancellationToken);
            Assert.Empty(allBadRemainder.Entries);
            Assert.Equal(1, allBadRemainder.InvalidReceiptCount);
            Assert.False(allBadRemainder.HasMore);
            Assert.Null(allBadRemainder.NextCursor);

            LibraryLifecycleHistoryPage directFirst =
                await service.GetHistoryAsync(
                    firstAssetId,
                    limit: 20,
                    cancellationToken);
            Assert.NotNull(directFirst.NextCursor);
            LibraryLifecycleHistoryPage directSecond =
                await service.GetHistoryAsync(
                    firstAssetId,
                    limit: 20,
                    directFirst.NextCursor,
                    cancellationToken);
            Assert.Contains(
                directSecond.Entries,
                entry => entry.OperationId == Guid.Parse(
                    "70000000-0000-0000-0000-000000000001"));
            Assert.False(directSecond.HasMore);

            LibraryAssetDetailsDto details =
                ImageDetails(firstAssetId, "sample.png");
            LibraryInspectorViewModel inspector = CreateInspector(
                service,
                details);

            Assert.True(await inspector.TryLoadAsync(
                details,
                cancellationToken));
            Assert.Equal(
                Microsoft.UI.Xaml.Visibility.Visible,
                inspector.LifecycleHistoryVisibility);

            await inspector.ToggleLifecycleHistoryCommand.ExecuteAsync(null);

            Assert.True(inspector.HasLoadedLifecycleHistory);
            Assert.True(inspector.IsLifecycleHistoryExpanded);
            Assert.Equal(19, inspector.LifecycleHistoryRows.Count);
            Assert.Contains(
                $"操作 ID：{newestValidId:D}",
                inspector.LifecycleHistoryRows[0].OperationIdText);
            Assert.Contains(
                "000000000020",
                inspector.LifecycleHistoryRows[0].OperationIdText);
            Assert.Contains(
                "000000000019",
                inspector.LifecycleHistoryRows[1].OperationIdText);
            Assert.Contains(
                "000000000018",
                inspector.LifecycleHistoryRows[2].OperationIdText);
            Assert.Contains(
                "历史操作回执无法解码",
                inspector.LifecycleHistoryStatusMessage);
            Assert.Contains(
                "还有更早",
                inspector.LifecycleHistoryStatusMessage);
            Assert.True(inspector.HasMoreLifecycleHistory);
            Assert.Equal(
                Microsoft.UI.Xaml.Visibility.Visible,
                inspector.LifecycleHistoryLoadMoreVisibility);
            Assert.DoesNotContain(
                inspector.LifecycleHistoryRows,
                row => row.OperationIdText.Contains(
                    "000000000100",
                    StringComparison.OrdinalIgnoreCase));

            await inspector.LoadMoreLifecycleHistoryCommand
                .ExecuteAsync(null);

            Assert.Equal(20, inspector.LifecycleHistoryRows.Count);
            Assert.False(inspector.HasMoreLifecycleHistory);
            Assert.Equal(
                Microsoft.UI.Xaml.Visibility.Collapsed,
                inspector.LifecycleHistoryLoadMoreVisibility);
            Assert.Contains(
                Guid.Parse(
                    "70000000-0000-0000-0000-000000000001"),
                inspector.LifecycleHistoryRows
                    .Select(row => row.OperationId));
            Assert.Contains(
                "历史操作回执无法解码",
                inspector.LifecycleHistoryStatusMessage);

            inspector.SetCurrentSelectionAssetId(otherAssetId);
            Assert.Empty(inspector.LifecycleHistoryRows);
            Assert.False(inspector.IsLifecycleHistoryExpanded);
            Assert.False(inspector.HasLoadedLifecycleHistory);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (root.Exists)
            {
                root.Delete(recursive: true);
            }
        }
    }

    private static LibraryInspectorViewModel CreateInspector(
        ILibraryLifecycleHistoryService history,
        LibraryAssetDetailsDto details)
    {
        IUiStringProvider strings =
            UiStringTestData.FromResources("zh-Hans");
        var metadata = new MetadataEditorViewModel(
            new FixedMetadataEditorService(details.Metadata),
            new ProductionDebounceScheduler(TimeProvider.System),
            strings);
        return new LibraryInspectorViewModel(
            metadata,
            new FixedPreviewResolver(details.Card),
            strings: strings,
            lifecycleHistory: history);
    }

    private static LibraryAssetDetailsDto ImageDetails(
        Guid assetId,
        string filename)
    {
        var owner = new MetadataOwner(
            MetadataOwnerKind.MediaAsset,
            assetId);
        var card = new LibraryAssetDto(
            assetId,
            filename,
            filename,
            MediaKind.Image,
            DateTimeOffset.Parse("2026-12-05T00:00:00Z"),
            MetadataVersion: 3,
            RelativePath: filename,
            LifecycleVersion: 21,
            LifecycleState: LibraryLifecycleState.Active);
        return new LibraryAssetDetailsDto(
            card,
            new MetadataDocument(
                owner,
                filename,
                [],
                null,
                [],
                3),
            16,
            new string('A', 64));
    }

    private static void AddEncodedOperation(
        MediaDesktopDbContext database,
        LibraryLifecycleHostScope scope,
        Guid assetId,
        Guid operationId,
        DateTimeOffset recordedAtUtc,
        long fromVersion,
        string relativePath = "sample.png")
    {
        var content = new LibraryLifecycleContentIdentity(
            MediaKind.Image,
            LibraryAssetEntryKind.File,
            new string('B', 64),
            16);
        var request = new LibraryLifecycleRequest(
            scope,
            operationId,
            assetId,
            LibraryLifecycleAction.Archive,
            ExpectedMetadataVersion: 3,
            ExpectedLifecycleVersion: fromVersion);
        var binding = new LibraryLifecycleBinding(
            scope,
            assetId,
            MetadataVersion: 3,
            LifecycleVersion: fromVersion,
            Content: content,
            NormalizedRelativePath: relativePath);
        var preview = new LibraryLifecyclePreview(
            request,
            binding,
            LibraryLifecycleState.Active,
            LibraryLifecycleState.Archived);
        var result = binding with
        {
            LifecycleVersion = fromVersion + 1
        };
        EncodedLibraryLifecycleOperation encoded =
            LibraryLifecycleOperationCodec.Encode(preview, result);
        database.LibraryLifecycleOperations.Add(
            new LibraryLifecycleOperationRow
            {
                OperationId = operationId,
                AssetId = assetId,
                PayloadVersion = LibraryLifecycleOperationCodec
                    .CurrentPayloadVersion,
                IntentJson = encoded.IntentJson,
                ResultJson = encoded.ResultJson,
                RecordedAtUtc = recordedAtUtc
            });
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
            ObjectDisposedException.ThrowIf(
                _disposed,
                this);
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

    private sealed class BlockingHistoryService
        : ILibraryLifecycleHistoryService
    {
        public TaskCompletionSource Started { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<LibraryLifecycleHistoryPage> GetHistoryAsync(
            Guid assetId,
            int limit,
            CancellationToken cancellationToken)
        {
            _ = assetId;
            _ = limit;
            _ = cancellationToken;
            Started.TrySetResult();
            await Release.Task;
            var scope = new LibraryLifecycleHostScope(
                SpaceIdentityState.LegacyUnassigned,
                default,
                Guid.NewGuid());
            return new LibraryLifecycleHistoryPage(
                scope,
                [
                    new LibraryLifecycleHistoryEntry(
                        Guid.NewGuid(),
                        LibraryLifecycleAction.Archive,
                        LibraryLifecycleState.Active,
                        LibraryLifecycleState.Archived,
                        2,
                        DateTimeOffset.Parse(
                            "2026-12-05T00:00:00Z"))
                ],
                HasMore: false,
                InvalidReceiptCount: 0);
        }
    }

    private sealed class PagedBlockingHistoryService(Guid assetId)
        : ILibraryLifecycleHistoryService
    {
        private readonly LibraryLifecycleHostScope _scope = new(
            SpaceIdentityState.LegacyUnassigned,
            default,
            Guid.NewGuid());

        public TaskCompletionSource OlderStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource ReleaseOlder { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int OlderReadCount { get; private set; }

        public Task<LibraryLifecycleHistoryPage> GetHistoryAsync(
            Guid requestedAssetId,
            int limit,
            CancellationToken cancellationToken) =>
            GetHistoryAsync(
                requestedAssetId,
                limit,
                after: null,
                cancellationToken);

        public async Task<LibraryLifecycleHistoryPage> GetHistoryAsync(
            Guid requestedAssetId,
            int limit,
            LibraryLifecycleHistoryCursor? after,
            CancellationToken cancellationToken)
        {
            Assert.Equal(assetId, requestedAssetId);
            Assert.Equal(20, limit);
            if (after is null)
            {
                return new(
                    _scope,
                    [
                        new LibraryLifecycleHistoryEntry(
                            Guid.Parse(
                                "70000000-0000-0000-0000-000000000020"),
                            LibraryLifecycleAction.Archive,
                            LibraryLifecycleState.Active,
                            LibraryLifecycleState.Archived,
                            20,
                            DateTimeOffset.Parse(
                                "2026-12-05T00:20:00Z"))
                    ],
                    HasMore: true,
                    InvalidReceiptCount: 0,
                    new(
                        "70000000-0000-0000-0000-000000000020",
                        DateTimeOffset.Parse(
                            "2026-12-05T00:20:00Z").UtcTicks));
            }

            OlderReadCount++;
            OlderStarted.TrySetResult();
            await ReleaseOlder.Task.WaitAsync(cancellationToken);
            return new(
                _scope,
                [
                    new LibraryLifecycleHistoryEntry(
                        Guid.Parse(
                            "70000000-0000-0000-0000-000000000001"),
                        LibraryLifecycleAction.Restore,
                        LibraryLifecycleState.Archived,
                        LibraryLifecycleState.Active,
                        1,
                        DateTimeOffset.Parse(
                            "2026-12-05T00:01:00Z"))
                ],
                HasMore: false,
                InvalidReceiptCount: 0);
        }
    }

    private sealed class FixedMetadataEditorService(
        MetadataDocument document)
        : IMetadataEditorService
    {
        public Task<MetadataDocument?> LoadAsync(
            MetadataOwner owner,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<MetadataDocument?>(
                document with { Owner = owner });
        }

        public Task<MetadataSaveResult> SaveAsync(
            MetadataOwner owner,
            MetadataUpdate update,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class FixedPreviewResolver(
        LibraryAssetDto card)
        : IMediaPreviewResolver
    {
        public Task<PreviewDescriptor> ResolveAsync(
            MetadataOwner owner,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _ = owner;
            return Task.FromResult(
                new PreviewDescriptor(
                    card.MediaKind,
                    card.ActualFilename,
                    Exists: true,
                    card.Id,
                    card.ActualFilename));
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
