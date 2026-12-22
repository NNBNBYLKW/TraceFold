using System.Security.Principal;
using System.Reflection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.UI.Xaml;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Preview;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Software;
using TraceFold.Media.Application.Software.Import;
using TraceFold.Media.Application.Software.Launch;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Composition;
using TraceFold.Media.Desktop.Lifecycle;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Preferences;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Desktop.Tests.Support;
using TraceFold.Media.Domain.Metadata;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Settings;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Persistence;

[Trait("Effects", "OwnedNativeFilesystemSqlite")]
public sealed class SoftwareLaunchHistoryInspectorPersistenceTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Production_history_and_inspector_isolate_same_name_packages()
    {
        DirectoryInfo fixture = Directory.CreateTempSubdirectory(
            "tracefold-software-launch-history-");
        try
        {
            string databasePath = Path.Combine(
                fixture.FullName,
                "media-desktop.db");
            var factory = new ContextFactory(databasePath);
            await using (MediaDesktopDbContext context =
                factory.CreateDbContext())
            {
                await context.Database.MigrateAsync(
                    TestContext.Current.CancellationToken);
            }

            Guid firstPackageId = Guid.Parse(
                "81000000-0000-0000-0000-000000000101");
            Guid secondPackageId = Guid.Parse(
                "81000000-0000-0000-0000-000000000102");
            var importStore = new EfSoftwareImportStore(
                factory,
                new FixedTimeProvider(Now));
            await SeedCommittedAsync(
                importStore,
                firstPackageId,
                "Same Horizon Package");
            await SeedCommittedAsync(
                importStore,
                secondPackageId,
                "Same Horizon Package");

            var catalog = new EfSoftwareLaunchCatalogReader(factory);
            SoftwareLaunchCatalogSnapshot first =
                Assert.IsType<SoftwareLaunchCatalogSnapshot>(
                    await catalog.ReadAsync(
                        firstPackageId,
                        firstPackageId,
                        TestContext.Current.CancellationToken));
            SoftwareLaunchCatalogSnapshot second =
                Assert.IsType<SoftwareLaunchCatalogSnapshot>(
                    await catalog.ReadAsync(
                        secondPackageId,
                        secondPackageId,
                        TestContext.Current.CancellationToken));
            SoftwareLaunchPlan firstPlan = SoftwareLaunchPlanner.Create(
                first,
                new(
                    firstPackageId,
                    firstPackageId,
                    first.MetadataVersion,
                    first.LifecycleVersion,
                    LaunchOrdinal: 0));
            SoftwareLaunchPlan secondPlan = SoftwareLaunchPlanner.Create(
                second,
                new(
                    secondPackageId,
                    secondPackageId,
                    second.MetadataVersion,
                    second.LifecycleVersion,
                    LaunchOrdinal: 0));

            var ledger = new EfSoftwareLaunchLedgerStore(factory);
            Guid firstOlder = Guid.Parse(
                "82000000-0000-4000-8000-000000000001");
            Guid firstNewer = Guid.Parse(
                "82000000-0000-4000-8000-000000000002");
            Guid secondOnly = Guid.Parse(
                "82000000-0000-4000-8000-000000000101");
            SoftwareLaunchLedgerIntent firstOlderIntent =
                SoftwareLaunchLedgerIntent.FromPlan(
                    firstOlder,
                    firstPlan);
            await ledger.RecordStartingAsync(
                new(firstOlderIntent, Now.AddMinutes(-30)),
                TestContext.Current.CancellationToken);
            await ledger.AppendTransitionAsync(
                new SoftwareLaunchNotStartedTransition(
                    Guid.NewGuid(),
                    firstOlder,
                    ExpectedRevision: 0,
                    Now.AddMinutes(-29),
                    new SoftwareLaunchNoProcessCreatedEvidence(
                        Guid.NewGuid(),
                        firstOlder,
                        firstOlderIntent.ConfigFingerprint,
                        SoftwareLaunchNotStartedReason
                            .RejectedBeforeProcessCreation)),
                TestContext.Current.CancellationToken);
            await ledger.RecordStartingAsync(
                new(
                    SoftwareLaunchLedgerIntent.FromPlan(
                        firstNewer,
                        firstPlan),
                    Now.AddMinutes(-10)),
                TestContext.Current.CancellationToken);
            await ledger.RecordStartingAsync(
                new(
                    SoftwareLaunchLedgerIntent.FromPlan(
                        secondOnly,
                        secondPlan),
                    Now),
                TestContext.Current.CancellationToken);

            IUiStringProvider strings =
                UiStringTestData.FromResources("zh-Hans");
            var inspector = new LibraryInspectorViewModel(
                new MetadataEditorViewModel(
                    new EmptyMetadataService(),
                    new ImmediateDebounceScheduler(),
                    strings),
                new NoPreviewResolver(),
                softwareCatalog: catalog,
                strings: strings,
                softwareLaunchHistory: ledger);

            Assert.True(await inspector.TryLoadAsync(
                Details(firstPackageId, "Package-A"),
                TestContext.Current.CancellationToken));
            Assert.Equal(
                [firstNewer, firstOlder],
                inspector.SoftwareLaunchHistoryRows.Select(
                    row => row.LaunchId));
            Assert.Contains(
                "未启动",
                inspector.SoftwareLaunchHistoryRows[1].Label);
            Assert.DoesNotContain(
                secondOnly,
                inspector.SoftwareLaunchHistoryRows.Select(
                    row => row.LaunchId));

            Assert.True(await inspector.TryLoadAsync(
                Details(secondPackageId, "Package-B"),
                TestContext.Current.CancellationToken));
            SoftwareLaunchHistoryRowViewModel only =
                Assert.Single(inspector.SoftwareLaunchHistoryRows);
            Assert.Equal(secondOnly, only.LaunchId);
            Assert.Contains("正在开始", only.Label);
            Assert.False(inspector.HasMoreSoftwareLaunchHistory);
            Assert.Equal(
                Visibility.Collapsed,
                inspector.SoftwareLaunchHistoryStatusVisibility);
            Assert.DoesNotContain(
                firstNewer,
                inspector.SoftwareLaunchHistoryRows.Select(
                    row => row.LaunchId));
        }
        finally
        {
            if (Directory.Exists(fixture.FullName))
                Directory.Delete(fixture.FullName, recursive: true);
        }
    }

    [Fact]
    public async Task History_orders_utc_ticks_and_ties_before_applying_limit()
    {
        DirectoryInfo fixture = Directory.CreateTempSubdirectory(
            "tracefold-software-history-limit-");
        try
        {
            string databasePath = Path.Combine(
                fixture.FullName,
                "media-desktop.db");
            var factory = new ContextFactory(databasePath);
            await using (MediaDesktopDbContext context =
                factory.CreateDbContext())
            {
                await context.Database.MigrateAsync(
                    TestContext.Current.CancellationToken);
            }

            Guid packageId = Guid.Parse(
                "81000000-0000-0000-0000-000000000201");
            var importStore = new EfSoftwareImportStore(
                factory,
                new FixedTimeProvider(Now));
            await SeedCommittedAsync(
                importStore,
                packageId,
                "Long-running package");
            var catalog = new EfSoftwareLaunchCatalogReader(factory);
            SoftwareLaunchCatalogSnapshot package =
                Assert.IsType<SoftwareLaunchCatalogSnapshot>(
                    await catalog.ReadAsync(
                        packageId,
                        packageId,
                        TestContext.Current.CancellationToken));

            DateTimeOffset baseTime = Now.AddDays(-10);
            var rows =
                new List<SoftwareLaunchOperationRow>(2053);
            for (int index = 0; index < 2050; index++)
            {
                DateTimeOffset updated =
                    baseTime.AddSeconds(index);
                rows.Add(Operation(
                    package,
                    LaunchId(index + 1),
                    launchOrdinal: index % 2,
                    updated));
            }
            DateTimeOffset tieUtc = Now;
            rows.Add(Operation(
                package,
                LaunchId(2051),
                launchOrdinal: 0,
                tieUtc.ToOffset(TimeSpan.FromHours(2))));
            rows.Add(Operation(
                package,
                LaunchId(2052),
                launchOrdinal: 0,
                tieUtc.ToOffset(TimeSpan.FromHours(-5))));
            rows.Add(Operation(
                package,
                LaunchId(2053),
                launchOrdinal: 0,
                tieUtc.AddSeconds(-1)));

            await using (MediaDesktopDbContext context =
                factory.CreateDbContext())
            {
                context.SoftwareLaunchOperations.AddRange(rows);
                await context.SaveChangesAsync(
                    TestContext.Current.CancellationToken);
            }

            var store = new EfSoftwareLaunchLedgerStore(factory);
            SoftwareLaunchHistoryObservation history =
                await store.ReadRecentAsync(
                    packageId,
                    packageId,
                    maximumRecords: 20,
                    TestContext.Current.CancellationToken);

            Assert.True(history.HasMore);
            Assert.Equal(20, history.Entries.Count);
            Assert.Equal(
                [LaunchId(2052), LaunchId(2051), LaunchId(2053)],
                history.Entries.Take(3).Select(
                    entry => entry.LaunchId));
            Assert.All(
                history.Entries,
                entry =>
                {
                    Assert.Equal(packageId, package.PackageId);
                    Assert.Equal(
                        SoftwareLaunchLedgerState.Starting,
                        entry.State);
                });
        }
        finally
        {
            if (Directory.Exists(fixture.FullName))
                Directory.Delete(fixture.FullName, recursive: true);
        }
    }

    [Fact]
    public async Task Paged_history_uses_utc_ticks_and_launch_id_cursor_without_duplicates()
    {
        DirectoryInfo fixture = Directory.CreateTempSubdirectory(
            "tracefold-software-history-cursor-");
        try
        {
            string databasePath = Path.Combine(
                fixture.FullName,
                "media-desktop.db");
            var factory = new ContextFactory(databasePath);
            await using (MediaDesktopDbContext context =
                factory.CreateDbContext())
            {
                await context.Database.MigrateAsync(
                    TestContext.Current.CancellationToken);
            }

            Guid packageId = Guid.Parse(
                "81000000-0000-0000-0000-000000000202");
            var importStore = new EfSoftwareImportStore(
                factory,
                new FixedTimeProvider(Now));
            await SeedCommittedAsync(
                importStore,
                packageId,
                "Cursor package");
            var catalog = new EfSoftwareLaunchCatalogReader(factory);
            SoftwareLaunchCatalogSnapshot package =
                Assert.IsType<SoftwareLaunchCatalogSnapshot>(
                    await catalog.ReadAsync(
                        packageId,
                        packageId,
                        TestContext.Current.CancellationToken));
            var rows = new List<SoftwareLaunchOperationRow>(45);
            for (int index = 1; index <= 45; index++)
            {
                rows.Add(Operation(
                    package,
                    LaunchId(index),
                    launchOrdinal: index % 2,
                    Now.ToOffset(
                        TimeSpan.FromHours(index % 3 - 1))));
            }
            await using (MediaDesktopDbContext context =
                factory.CreateDbContext())
            {
                context.SoftwareLaunchOperations.AddRange(rows);
                await context.SaveChangesAsync(
                    TestContext.Current.CancellationToken);
            }

            var store = new EfSoftwareLaunchLedgerStore(factory);
            SoftwareLaunchHistoryPage first =
                await store.ReadPageAsync(
                    packageId,
                    packageId,
                    maximumRecords: 20,
                    after: null,
                    TestContext.Current.CancellationToken);
            Assert.True(first.HasMore);
            Assert.NotNull(first.NextCursor);
            Assert.Equal(
                Enumerable.Range(26, 20)
                    .Reverse()
                    .Select(LaunchId),
                first.Entries.Select(entry => entry.LaunchId));

            SoftwareLaunchHistoryPage second =
                await store.ReadPageAsync(
                    packageId,
                    packageId,
                    maximumRecords: 20,
                    first.NextCursor,
                    TestContext.Current.CancellationToken);
            Assert.True(second.HasMore);
            Assert.NotNull(second.NextCursor);
            Assert.Equal(
                Enumerable.Range(6, 20)
                    .Reverse()
                    .Select(LaunchId),
                second.Entries.Select(entry => entry.LaunchId));

            SoftwareLaunchHistoryPage third =
                await store.ReadPageAsync(
                    packageId,
                    packageId,
                    maximumRecords: 20,
                    second.NextCursor,
                    TestContext.Current.CancellationToken);
            Assert.False(third.HasMore);
            Assert.Null(third.NextCursor);
            Assert.Equal(
                Enumerable.Range(1, 5)
                    .Reverse()
                    .Select(LaunchId),
                third.Entries.Select(entry => entry.LaunchId));

            Guid[] all = first.Entries
                .Concat(second.Entries)
                .Concat(third.Entries)
                .Select(entry => entry.LaunchId)
                .ToArray();
            Assert.Equal(45, all.Distinct().Count());

            SoftwareLaunchHistoryObservation legacy =
                await store.ReadRecentAsync(
                    packageId,
                    packageId,
                    maximumRecords: 20,
                    TestContext.Current.CancellationToken);
            Assert.True(legacy.HasMore);
            Assert.Equal(
                first.Entries.Select(entry => entry.LaunchId),
                legacy.Entries.Select(entry => entry.LaunchId));

            var reopenedFactory = new ContextFactory(databasePath);
            var reopenedStore = new EfSoftwareLaunchLedgerStore(
                reopenedFactory);
            SoftwareLaunchHistoryPage reopened =
                await reopenedStore.ReadPageAsync(
                    packageId,
                    packageId,
                    maximumRecords: 20,
                    after: null,
                    TestContext.Current.CancellationToken);
            Assert.Equal(
                first.Entries.Select(entry => entry.LaunchId),
                reopened.Entries.Select(entry => entry.LaunchId));
            Assert.NotNull(reopened.NextCursor);
        }
        finally
        {
            if (Directory.Exists(fixture.FullName))
                Directory.Delete(fixture.FullName, recursive: true);
        }
    }

    [Fact]
    public async Task
        Ordinal_filter_and_raw_case_cursor_preserve_the_complete_sql_order()
    {
        DirectoryInfo fixture = Directory.CreateTempSubdirectory(
            "tracefold-software-history-ordinal-");
        try
        {
            string databasePath = Path.Combine(
                fixture.FullName,
                "media-desktop.db");
            var factory = new ContextFactory(databasePath);
            await using (MediaDesktopDbContext context =
                factory.CreateDbContext())
            {
                await context.Database.MigrateAsync(
                    TestContext.Current.CancellationToken);
            }

            Guid packageId = Guid.Parse(
                "81000000-0000-0000-0000-000000000204");
            var importStore = new EfSoftwareImportStore(
                factory,
                new FixedTimeProvider(Now));
            await SeedCommittedAsync(
                importStore,
                packageId,
                "Ordinal history package");
            await using (MediaDesktopDbContext context =
                factory.CreateDbContext())
            {
                context.SoftwarePackageEntries.AddRange(
                    new SoftwarePackageEntryRow
                    {
                        AssetId = packageId,
                        RawOrdinal = 2,
                        RelativePath = "tool-a/tool.exe",
                        CollisionKey = "TOOL-A/TOOL.EXE",
                        Kind = SoftwareEntryKind.File,
                        Length = 3,
                        Sha256 = new string('B', 64)
                    },
                    new SoftwarePackageEntryRow
                    {
                        AssetId = packageId,
                        RawOrdinal = 3,
                        RelativePath = "tool-b/tool.exe",
                        CollisionKey = "TOOL-B/TOOL.EXE",
                        Kind = SoftwareEntryKind.File,
                        Length = 3,
                        Sha256 = new string('B', 64)
                    });
                context.SoftwareLaunchEntries.AddRange(
                    new SoftwareLaunchEntryRow
                    {
                        AssetId = packageId,
                        Ordinal = 1,
                        RelativeFile = "tool-a/tool.exe",
                        ArgumentsJson = "[]",
                        RelativeWorkingDirectory = "tool-a"
                    },
                    new SoftwareLaunchEntryRow
                    {
                        AssetId = packageId,
                        Ordinal = 2,
                        RelativeFile = "tool-b/tool.exe",
                        ArgumentsJson = "[]",
                        RelativeWorkingDirectory = "tool-b"
                    });
                await context.SaveChangesAsync(
                    TestContext.Current.CancellationToken);
            }

            var catalog = new EfSoftwareLaunchCatalogReader(factory);
            SoftwareLaunchCatalogSnapshot package =
                Assert.IsType<SoftwareLaunchCatalogSnapshot>(
                    await catalog.ReadAsync(
                        packageId,
                        packageId,
                        TestContext.Current.CancellationToken));
            string upperA =
                "83000000-0000-4000-8000-00000000000A";
            string lowerB =
                "83000000-0000-4000-8000-00000000000B"
                    .ToLowerInvariant();
            string upperC =
                "83000000-0000-4000-8000-00000000000C";
            string otherOne =
                "83000000-0000-4000-8000-000000000101";
            string otherTwo =
                "83000000-0000-4000-8000-000000000102";
            await using (MediaDesktopDbContext context =
                factory.CreateDbContext())
            {
                context.SoftwareLaunchOperations.AddRange(
                    Operation(
                        package,
                        Guid.Parse(upperA),
                        launchOrdinal: 1,
                        Now),
                    Operation(
                        package,
                        Guid.Parse(lowerB),
                        launchOrdinal: 1,
                        Now),
                    Operation(
                        package,
                        Guid.Parse(upperC),
                        launchOrdinal: 1,
                        Now),
                    Operation(
                        package,
                        Guid.Parse(otherOne),
                        launchOrdinal: 2,
                        Now.AddMinutes(-1)),
                    Operation(
                        package,
                        Guid.Parse(otherTwo),
                        launchOrdinal: 2,
                        Now.AddMinutes(-2)));
                await context.SaveChangesAsync(
                    TestContext.Current.CancellationToken);
                await context.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE software_launch_operations
                    SET launch_id = {lowerB}
                    WHERE launch_id = {lowerB.ToUpperInvariant()};
                    """,
                    TestContext.Current.CancellationToken);
            }

            var store = new EfSoftwareLaunchLedgerStore(factory);
            var ordinalRows = new List<SoftwareLaunchHistoryEntry>();
            SoftwareLaunchHistoryCursor? cursor = null;
            do
            {
                SoftwareLaunchHistoryPage page =
                    await store.ReadOrdinalPageAsync(
                        packageId,
                        packageId,
                        launchOrdinal: 1,
                        maximumRecords: 1,
                        cursor,
                        TestContext.Current.CancellationToken);
                ordinalRows.AddRange(page.Entries);
                cursor = page.NextCursor;
            }
            while (cursor is not null);

            string[] expectedOrdinalRows =
            [
                lowerB,
                upperC,
                upperA
            ];
            Assert.True(
                ordinalRows.Select(entry =>
                        Assert.IsType<string>(entry.StoredLaunchId))
                    .SequenceEqual(
                        expectedOrdinalRows,
                        StringComparer.Ordinal));
            Assert.All(
                ordinalRows,
                entry => Assert.Equal(1, entry.LaunchOrdinal));
            Assert.Equal(
                3,
                ordinalRows.Select(entry => entry.LaunchId).Distinct().Count());

            var packageRows = new List<SoftwareLaunchHistoryEntry>();
            cursor = null;
            do
            {
                SoftwareLaunchHistoryPage page =
                    await store.ReadPageAsync(
                        packageId,
                        packageId,
                        maximumRecords: 2,
                        cursor,
                        TestContext.Current.CancellationToken);
                packageRows.AddRange(page.Entries);
                cursor = page.NextCursor;
            }
            while (cursor is not null);

            string[] expectedPackageRows =
            [
                lowerB,
                upperC,
                upperA,
                otherOne,
                otherTwo
            ];
            Assert.True(
                packageRows.Select(entry =>
                        Assert.IsType<string>(entry.StoredLaunchId))
                    .SequenceEqual(
                        expectedPackageRows,
                        StringComparer.Ordinal));
            Assert.Equal(
                expectedPackageRows.Length,
                packageRows.Select(entry => entry.LaunchId).Distinct().Count());
        }
        finally
        {
            if (Directory.Exists(fixture.FullName))
                Directory.Delete(fixture.FullName, recursive: true);
        }
    }

    [Fact]
    public async Task
        Status_reader_filters_in_sql_before_limits_and_keeps_raw_text_ties()
    {
        DirectoryInfo fixture = Directory.CreateTempSubdirectory(
            "tracefold-software-history-status-");
        try
        {
            string databasePath = Path.Combine(
                fixture.FullName,
                "media-desktop.db");
            var factory = new ContextFactory(databasePath);
            await using (MediaDesktopDbContext context =
                factory.CreateDbContext())
            {
                await context.Database.MigrateAsync(
                    TestContext.Current.CancellationToken);
            }

            Guid firstPackageId = Guid.Parse(
                "81000000-0000-0000-0000-000000000501");
            Guid secondPackageId = Guid.Parse(
                "81000000-0000-0000-0000-000000000502");
            var importStore = new EfSoftwareImportStore(
                factory,
                new FixedTimeProvider(Now));
            await SeedCommittedAsync(
                importStore,
                firstPackageId,
                "Same Horizon Package");
            await SeedCommittedAsync(
                importStore,
                secondPackageId,
                "Same Horizon Package");
            await AddToolLaunchEntriesAsync(factory, firstPackageId);
            var catalog = new EfSoftwareLaunchCatalogReader(factory);
            SoftwareLaunchCatalogSnapshot firstPackage =
                Assert.IsType<SoftwareLaunchCatalogSnapshot>(
                    await catalog.ReadAsync(
                        firstPackageId,
                        firstPackageId,
                        TestContext.Current.CancellationToken));
            SoftwareLaunchCatalogSnapshot secondPackage =
                Assert.IsType<SoftwareLaunchCatalogSnapshot>(
                    await catalog.ReadAsync(
                        secondPackageId,
                        secondPackageId,
                        TestContext.Current.CancellationToken));

            DateTimeOffset tieUtc = Now.AddDays(-2);
            var rows = new List<SoftwareLaunchOperationRow>();
            for (int index = 1; index <= 30; index++)
            {
                rows.Add(Operation(
                    firstPackage,
                    LaunchId(500 + index),
                    launchOrdinal: 0,
                    Now.AddMinutes(index),
                    SoftwareLaunchLedgerState.Exited));
            }
            for (int index = 1; index <= 25; index++)
            {
                rows.Add(Operation(
                    firstPackage,
                    TieLaunchId(index),
                    launchOrdinal: index == 1 ? 1 : 2,
                    tieUtc.ToOffset(
                        index % 2 == 0
                            ? TimeSpan.FromHours(2)
                            : TimeSpan.FromHours(-5)),
                    SoftwareLaunchLedgerState.NotStarted));
            }
            Guid unknownId = LaunchId(700);
            Guid otherPackageTarget = LaunchId(800);
            Guid startingId = LaunchId(701);
            Guid createdSuspendedId = LaunchId(702);
            Guid runningId = LaunchId(703);
            rows.Add(Operation(
                firstPackage,
                startingId,
                launchOrdinal: 0,
                tieUtc.AddMinutes(5),
                SoftwareLaunchLedgerState.Starting));
            rows.Add(Operation(
                firstPackage,
                createdSuspendedId,
                launchOrdinal: 0,
                tieUtc.AddMinutes(4),
                SoftwareLaunchLedgerState.CreatedSuspended));
            rows.Add(Operation(
                firstPackage,
                runningId,
                launchOrdinal: 0,
                tieUtc.AddMinutes(3),
                SoftwareLaunchLedgerState.Running));
            rows.Add(Operation(
                firstPackage,
                unknownId,
                launchOrdinal: 2,
                tieUtc.AddSeconds(1),
                SoftwareLaunchLedgerState.Unknown));
            rows.Add(Operation(
                secondPackage,
                otherPackageTarget,
                launchOrdinal: 0,
                Now.AddDays(3),
                SoftwareLaunchLedgerState.NotStarted));
            await using (MediaDesktopDbContext context =
                factory.CreateDbContext())
            {
                context.SoftwareLaunchOperations.AddRange(rows);
                await context.SaveChangesAsync(
                    TestContext.Current.CancellationToken);
                foreach (int index in Enumerable.Range(1, 25)
                    .Where(index => index % 2 == 1))
                {
                    string upper =
                        TieLaunchId(index).ToString("D").ToUpperInvariant();
                    string lower = upper.ToLowerInvariant();
                    await context.Database.ExecuteSqlInterpolatedAsync($"""
                        UPDATE software_launch_operations
                        SET launch_id = {lower},
                            no_process_evidence_launch_id = {lower}
                        WHERE launch_id = {upper};
                        """,
                        TestContext.Current.CancellationToken);
                }
            }

            string[] expectedTargetStoredIds =
                Enumerable.Range(1, 25)
                    .Select(index =>
                    {
                        string upper = TieLaunchId(index)
                            .ToString("D")
                            .ToUpperInvariant();
                        return index % 2 == 1
                            ? upper.ToLowerInvariant()
                            : upper;
                    })
                    .OrderByDescending(
                        value => value,
                        StringComparer.Ordinal)
                    .ToArray();
            var store = new EfSoftwareLaunchLedgerStore(factory);

            SoftwareLaunchHistoryPage firstAll =
                await store.ReadPageAsync(
                    firstPackageId,
                    firstPackageId,
                    maximumRecords: 20,
                    after: null,
                    TestContext.Current.CancellationToken);
            Assert.True(firstAll.HasMore);
            Assert.Equal(20, firstAll.Entries.Count);
            Assert.All(
                firstAll.Entries,
                entry => Assert.Equal(
                    SoftwareLaunchLedgerState.Exited,
                    entry.State));
            Assert.DoesNotContain(
                firstAll.Entries,
                entry => entry.LaunchId == unknownId
                    || entry.LaunchId == otherPackageTarget);

            SoftwareLaunchHistoryObservation legacy =
                await store.ReadRecentAsync(
                    firstPackageId,
                    firstPackageId,
                    maximumRecords: 20,
                    TestContext.Current.CancellationToken);
            Assert.Equal(
                firstAll.Entries.Select(entry => entry.LaunchId),
                legacy.Entries.Select(entry => entry.LaunchId));

            SoftwareLaunchHistoryPage exitedFirst =
                await store.ReadStatusPageAsync(
                    firstPackageId,
                    firstPackageId,
                    SoftwareLaunchLedgerState.Exited,
                    maximumRecords: 20,
                    after: null,
                    TestContext.Current.CancellationToken);
            Assert.True(exitedFirst.HasMore);
            Assert.NotNull(exitedFirst.NextCursor);
            SoftwareLaunchHistoryPage exitedSecond =
                await store.ReadStatusPageAsync(
                    firstPackageId,
                    firstPackageId,
                    SoftwareLaunchLedgerState.Exited,
                    maximumRecords: 20,
                    exitedFirst.NextCursor,
                    TestContext.Current.CancellationToken);
            Assert.False(exitedSecond.HasMore);
            Assert.Null(exitedSecond.NextCursor);
            SoftwareLaunchHistoryEntry[] exitedEntries = exitedFirst.Entries
                .Concat(exitedSecond.Entries)
                .ToArray();
            Assert.Equal(30, exitedEntries.Length);
            Assert.All(
                exitedEntries,
                entry => Assert.Equal(
                    SoftwareLaunchLedgerState.Exited,
                    entry.State));

            SoftwareLaunchHistoryPage statusFirst =
                await store.ReadStatusPageAsync(
                    firstPackageId,
                    firstPackageId,
                    SoftwareLaunchLedgerState.NotStarted,
                    maximumRecords: 20,
                    after: null,
                    TestContext.Current.CancellationToken);
            Assert.True(statusFirst.HasMore);
            Assert.NotNull(statusFirst.NextCursor);
            Assert.Equal(20, statusFirst.Entries.Count);
            SoftwareLaunchHistoryPage statusSecond =
                await store.ReadStatusPageAsync(
                    firstPackageId,
                    firstPackageId,
                    SoftwareLaunchLedgerState.NotStarted,
                    maximumRecords: 20,
                    statusFirst.NextCursor,
                    TestContext.Current.CancellationToken);
            Assert.False(statusSecond.HasMore);
            Assert.Null(statusSecond.NextCursor);
            Assert.Equal(5, statusSecond.Entries.Count);
            SoftwareLaunchHistoryEntry[] targetEntries = statusFirst.Entries
                .Concat(statusSecond.Entries)
                .ToArray();
            Assert.All(
                targetEntries,
                entry => Assert.Equal(
                    SoftwareLaunchLedgerState.NotStarted,
                    entry.State));
            Assert.True(
                targetEntries.Select(entry =>
                        Assert.IsType<string>(entry.StoredLaunchId))
                    .SequenceEqual(
                        expectedTargetStoredIds,
                        StringComparer.Ordinal));
            Assert.Equal(
                25,
                targetEntries.Select(entry => entry.LaunchId)
                    .Distinct()
                    .Count());
            Assert.DoesNotContain(
                targetEntries,
                entry => entry.LaunchId == unknownId
                    || entry.LaunchId == otherPackageTarget);

            SoftwareLaunchHistoryPage unknownPage =
                await store.ReadStatusPageAsync(
                    firstPackageId,
                    firstPackageId,
                    SoftwareLaunchLedgerState.Unknown,
                    maximumRecords: 20,
                    after: null,
                    TestContext.Current.CancellationToken);
            SoftwareLaunchHistoryEntry unknown =
                Assert.Single(unknownPage.Entries);
            Assert.Equal(unknownId, unknown.LaunchId);
            Assert.Equal(
                SoftwareLaunchLedgerState.Unknown,
                unknown.State);

            foreach ((Guid expectedId,
                SoftwareLaunchLedgerState state) in new[]
                {
                    (startingId, SoftwareLaunchLedgerState.Starting),
                    (
                        createdSuspendedId,
                        SoftwareLaunchLedgerState.CreatedSuspended),
                    (runningId, SoftwareLaunchLedgerState.Running)
                })
            {
                SoftwareLaunchHistoryPage statePage =
                    await store.ReadStatusPageAsync(
                        firstPackageId,
                        firstPackageId,
                        state,
                        maximumRecords: 20,
                        after: null,
                        TestContext.Current.CancellationToken);
                SoftwareLaunchHistoryEntry row =
                    Assert.Single(statePage.Entries);
                Assert.Equal(expectedId, row.LaunchId);
                Assert.Equal(state, row.State);
            }

            var ordinalTwoStatus = new List<SoftwareLaunchHistoryEntry>();
            SoftwareLaunchHistoryCursor? cursor = null;
            do
            {
                SoftwareLaunchHistoryPage page =
                    await store.ReadOrdinalStatusPageAsync(
                        firstPackageId,
                        firstPackageId,
                        launchOrdinal: 2,
                        SoftwareLaunchLedgerState.NotStarted,
                        maximumRecords: 20,
                        cursor,
                        TestContext.Current.CancellationToken);
                ordinalTwoStatus.AddRange(page.Entries);
                cursor = page.NextCursor;
            }
            while (cursor is not null);
            string[] expectedOrdinalTwoIds =
                Enumerable.Range(2, 24)
                    .Select(index =>
                    {
                        string upper = TieLaunchId(index)
                            .ToString("D")
                            .ToUpperInvariant();
                        return index % 2 == 1
                            ? upper.ToLowerInvariant()
                            : upper;
                    })
                    .OrderByDescending(
                        value => value,
                        StringComparer.Ordinal)
                    .ToArray();
            Assert.Equal(24, ordinalTwoStatus.Count);
            Assert.All(
                ordinalTwoStatus,
                entry =>
                {
                    Assert.Equal(2, entry.LaunchOrdinal);
                    Assert.Equal(
                        SoftwareLaunchLedgerState.NotStarted,
                        entry.State);
                });
            Assert.True(
                ordinalTwoStatus.Select(entry =>
                        Assert.IsType<string>(entry.StoredLaunchId))
                    .SequenceEqual(
                        expectedOrdinalTwoIds,
                        StringComparer.Ordinal));

            SoftwareLaunchHistoryPage ordinalTwoAll =
                await store.ReadOrdinalPageAsync(
                    firstPackageId,
                    firstPackageId,
                    launchOrdinal: 2,
                    maximumRecords: 20,
                    after: null,
                    TestContext.Current.CancellationToken);
            Assert.True(ordinalTwoAll.HasMore);
            Assert.Equal(20, ordinalTwoAll.Entries.Count);
            Assert.Equal(
                unknownId,
                ordinalTwoAll.Entries[0].LaunchId);
            Assert.Contains(
                ordinalTwoAll.Entries,
                entry => entry.State
                    == SoftwareLaunchLedgerState.NotStarted);

            SoftwareLaunchLedgerException invalidState =
                await Assert.ThrowsAsync<SoftwareLaunchLedgerException>(
                    () => store.ReadStatusPageAsync(
                        firstPackageId,
                        firstPackageId,
                        (SoftwareLaunchLedgerState)999,
                        maximumRecords: 20,
                        after: null,
                        TestContext.Current.CancellationToken));
            Assert.Equal(
                SoftwareLaunchLedgerErrorCode.InvalidRequest,
                invalidState.Code);

            SoftwareLaunchHistoryPage otherPackagePage =
                await store.ReadStatusPageAsync(
                    secondPackageId,
                    secondPackageId,
                    SoftwareLaunchLedgerState.NotStarted,
                    maximumRecords: 20,
                    after: null,
                    TestContext.Current.CancellationToken);
            SoftwareLaunchHistoryEntry otherTarget =
                Assert.Single(otherPackagePage.Entries);
            Assert.Equal(otherPackageTarget, otherTarget.LaunchId);
        }
        finally
        {
            if (Directory.Exists(fixture.FullName))
                Directory.Delete(fixture.FullName, recursive: true);
        }
    }

    [Fact]
    public async Task
        Inspector_retries_a_failed_older_page_with_the_same_raw_tie_cursor()
    {
        DirectoryInfo fixture = Directory.CreateTempSubdirectory(
            "tracefold-software-history-tie-retry-");
        try
        {
            string databasePath = Path.Combine(
                fixture.FullName,
                "media-desktop.db");
            var factory = new ContextFactory(databasePath);
            await using (MediaDesktopDbContext context =
                factory.CreateDbContext())
            {
                await context.Database.MigrateAsync(
                    TestContext.Current.CancellationToken);
            }

            Guid packageId = Guid.Parse(
                "81000000-0000-0000-0000-000000000505");
            var importStore = new EfSoftwareImportStore(
                factory,
                new FixedTimeProvider(Now));
            await SeedCommittedAsync(
                importStore,
                packageId,
                "Tie Retry Package");
            await AddToolLaunchEntriesAsync(factory, packageId);
            var catalog = new EfSoftwareLaunchCatalogReader(factory);
            SoftwareLaunchCatalogSnapshot package =
                Assert.IsType<SoftwareLaunchCatalogSnapshot>(
                    await catalog.ReadAsync(
                        packageId,
                        packageId,
                        TestContext.Current.CancellationToken));
            DateTimeOffset tieUtc = Now.AddDays(-2);
            var rows = new List<SoftwareLaunchOperationRow>();
            for (int index = 1; index <= 24; index++)
            {
                rows.Add(Operation(
                    package,
                    TieLaunchId(index),
                    launchOrdinal: 2,
                    tieUtc.ToOffset(
                        index % 2 == 0
                            ? TimeSpan.FromHours(2)
                            : TimeSpan.FromHours(-5)),
                    SoftwareLaunchLedgerState.NotStarted));
            }
            await using (MediaDesktopDbContext context =
                factory.CreateDbContext())
            {
                context.SoftwareLaunchOperations.AddRange(rows);
                await context.SaveChangesAsync(
                    TestContext.Current.CancellationToken);
                foreach (int index in Enumerable.Range(1, 24)
                    .Where(index => index % 2 == 1))
                {
                    string upper =
                        TieLaunchId(index).ToString("D").ToUpperInvariant();
                    string lower = upper.ToLowerInvariant();
                    await context.Database.ExecuteSqlInterpolatedAsync($"""
                        UPDATE software_launch_operations
                        SET launch_id = {lower},
                            no_process_evidence_launch_id = {lower}
                        WHERE launch_id = {upper};
                        """,
                        TestContext.Current.CancellationToken);
                }
            }

            string[] expectedRaw = Enumerable.Range(1, 24)
                .Select(index =>
                {
                    string upper = TieLaunchId(index)
                        .ToString("D")
                        .ToUpperInvariant();
                    return index % 2 == 1
                        ? upper.ToLowerInvariant()
                        : upper;
                })
                .OrderByDescending(
                    value => value,
                    StringComparer.Ordinal)
                .ToArray();
            Guid[] expectedIds = expectedRaw
                .Select(Guid.Parse)
                .ToArray();
            var history = new FailOnceOrdinalStatusHistoryReader(
                new EfSoftwareLaunchLedgerStore(factory));
            IUiStringProvider strings =
                UiStringTestData.FromResources("zh-Hans");
            var inspector = new LibraryInspectorViewModel(
                new MetadataEditorViewModel(
                    new EmptyMetadataService(),
                    new ImmediateDebounceScheduler(),
                    strings),
                new NoPreviewResolver(),
                softwareCatalog: catalog,
                strings: strings,
                softwareLaunchHistory: history);
            Assert.True(await inspector.TryLoadAsync(
                Details(packageId, "Tie-Retry"),
                TestContext.Current.CancellationToken));
            inspector.SelectedSoftwareLaunchHistoryStatus =
                inspector.SoftwareLaunchHistoryStatusOptions.Single(
                    option => option.State
                        == SoftwareLaunchLedgerState.NotStarted);
            await inspector.ApplySoftwareLaunchHistoryStatusFilterCommand
                .ExecuteAsync(null);
            inspector.SelectedSoftwareLaunchEntry =
                inspector.SoftwareLaunchEntryRows.Single(
                    row => row.Ordinal == 2);
            await inspector
                .FilterSoftwareLaunchHistoryBySelectedEntryCommand
                .ExecuteAsync(null);
            Assert.Equal(20, inspector.SoftwareLaunchHistoryRows.Count);
            Assert.True(inspector.HasMoreSoftwareLaunchHistory);
            Assert.Equal(
                expectedIds.Take(20),
                inspector.SoftwareLaunchHistoryRows.Select(
                    row => row.LaunchId));
            SoftwareLaunchHistoryRowViewModel[] retained =
                inspector.SoftwareLaunchHistoryRows.ToArray();

            history.FailNextAfterCursor = true;
            await inspector.LoadMoreSoftwareLaunchHistoryCommand
                .ExecuteAsync(null);
            Assert.Equal(20, inspector.SoftwareLaunchHistoryRows.Count);
            Assert.True(inspector.HasMoreSoftwareLaunchHistory);
            Assert.Equal(
                Visibility.Visible,
                inspector.SoftwareLaunchHistoryStatusVisibility);
            for (int index = 0; index < retained.Length; index++)
            {
                Assert.Same(
                    retained[index],
                    inspector.SoftwareLaunchHistoryRows[index]);
            }
            SoftwareLaunchHistoryCursor failedCursor =
                Assert.Single(history.AfterCursorRequests);
            Assert.Equal(
                expectedRaw[19],
                failedCursor.StoredLaunchId);
            Assert.Equal(expectedIds[19], failedCursor.LaunchId);
            Assert.Equal(
                tieUtc.UtcTicks,
                failedCursor.UpdatedAtUtc.UtcTicks);
            Assert.Equal(TimeSpan.Zero, failedCursor.UpdatedAtUtc.Offset);

            await inspector.LoadMoreSoftwareLaunchHistoryCommand
                .ExecuteAsync(null);
            Assert.Equal(2, history.AfterCursorRequests.Count);
            SoftwareLaunchHistoryCursor retryCursor =
                history.AfterCursorRequests[^1];
            Assert.Equal(
                failedCursor.UpdatedAtUtc.UtcTicks,
                retryCursor.UpdatedAtUtc.UtcTicks);
            Assert.Equal(
                failedCursor.UpdatedAtUtc.Offset,
                retryCursor.UpdatedAtUtc.Offset);
            Assert.Equal(failedCursor.LaunchId, retryCursor.LaunchId);
            Assert.Equal(
                failedCursor.StoredLaunchId,
                retryCursor.StoredLaunchId,
                StringComparer.Ordinal);
            Assert.Equal(24, inspector.SoftwareLaunchHistoryRows.Count);
            Assert.False(inspector.HasMoreSoftwareLaunchHistory);
            Assert.Equal(
                Visibility.Collapsed,
                inspector.SoftwareLaunchHistoryStatusVisibility);
            Assert.Equal(
                expectedIds,
                inspector.SoftwareLaunchHistoryRows.Select(
                    row => row.LaunchId));
        }
        finally
        {
            if (Directory.Exists(fixture.FullName))
                Directory.Delete(fixture.FullName, recursive: true);
        }
    }

    [Fact]
    public async Task
        Inspector_status_and_entry_filters_are_independent_and_reset_by_scope()
    {
        DirectoryInfo fixture = Directory.CreateTempSubdirectory(
            "tracefold-software-history-status-inspector-");
        try
        {
            string databasePath = Path.Combine(
                fixture.FullName,
                "media-desktop.db");
            var factory = new ContextFactory(databasePath);
            await using (MediaDesktopDbContext context =
                factory.CreateDbContext())
            {
                await context.Database.MigrateAsync(
                    TestContext.Current.CancellationToken);
            }

            Guid firstPackageId = Guid.Parse(
                "81000000-0000-0000-0000-000000000601");
            Guid secondPackageId = Guid.Parse(
                "81000000-0000-0000-0000-000000000602");
            var importStore = new EfSoftwareImportStore(
                factory,
                new FixedTimeProvider(Now));
            await SeedCommittedAsync(
                importStore,
                firstPackageId,
                "Same Horizon Package");
            await SeedCommittedAsync(
                importStore,
                secondPackageId,
                "Same Horizon Package");
            await AddToolLaunchEntriesAsync(factory, firstPackageId);
            var catalog = new EfSoftwareLaunchCatalogReader(factory);
            SoftwareLaunchCatalogSnapshot firstPackage =
                Assert.IsType<SoftwareLaunchCatalogSnapshot>(
                    await catalog.ReadAsync(
                        firstPackageId,
                        firstPackageId,
                        TestContext.Current.CancellationToken));
            SoftwareLaunchCatalogSnapshot secondPackage =
                Assert.IsType<SoftwareLaunchCatalogSnapshot>(
                    await catalog.ReadAsync(
                        secondPackageId,
                        secondPackageId,
                        TestContext.Current.CancellationToken));
            var rows = new List<SoftwareLaunchOperationRow>();
            for (int index = 1; index <= 5; index++)
            {
                rows.Add(Operation(
                    firstPackage,
                    LaunchId(600 + index),
                    launchOrdinal: 0,
                    Now.AddMinutes(60 + index),
                    SoftwareLaunchLedgerState.Exited));
            }
            for (int index = 1; index <= 3; index++)
            {
                rows.Add(Operation(
                    firstPackage,
                    LaunchId(610 + index),
                    launchOrdinal: 1,
                    Now.AddMinutes(30 + index),
                    SoftwareLaunchLedgerState.Exited));
            }
            rows.Add(Operation(
                firstPackage,
                LaunchId(620),
                launchOrdinal: 0,
                Now.AddMinutes(50),
                SoftwareLaunchLedgerState.Unknown));
            rows.Add(Operation(
                firstPackage,
                LaunchId(621),
                launchOrdinal: 1,
                Now.AddMinutes(28),
                SoftwareLaunchLedgerState.Unknown));
            rows.Add(Operation(
                firstPackage,
                LaunchId(622),
                launchOrdinal: 0,
                Now.AddMinutes(40),
                SoftwareLaunchLedgerState.NotStarted));
            for (int index = 1; index <= 23; index++)
            {
                rows.Add(Operation(
                    firstPackage,
                    LaunchId(630 + index),
                    launchOrdinal: 1,
                    Now.AddMinutes(20 - index),
                    SoftwareLaunchLedgerState.NotStarted));
            }
            Guid secondPackageLaunchId = LaunchId(700);
            rows.Add(Operation(
                secondPackage,
                secondPackageLaunchId,
                launchOrdinal: 0,
                Now.AddMinutes(-100)));
            await using (MediaDesktopDbContext context =
                factory.CreateDbContext())
            {
                context.SoftwareLaunchOperations.AddRange(rows);
                await context.SaveChangesAsync(
                    TestContext.Current.CancellationToken);
            }

            var store = new EfSoftwareLaunchLedgerStore(factory);
            IUiStringProvider strings =
                UiStringTestData.FromResources("zh-Hans");
            var inspector = new LibraryInspectorViewModel(
                new MetadataEditorViewModel(
                    new EmptyMetadataService(),
                    new ImmediateDebounceScheduler(),
                    strings),
                new NoPreviewResolver(),
                softwareCatalog: catalog,
                strings: strings,
                softwareLaunchHistory: store);
            Assert.True(await inspector.TryLoadAsync(
                Details(firstPackageId, "Package-A"),
                TestContext.Current.CancellationToken));
            Assert.Equal(7, inspector.SoftwareLaunchHistoryStatusOptions.Count);
            Assert.Equal(
                Visibility.Visible,
                inspector.SoftwareLaunchHistoryStatusFilterVisibility);
            Assert.Equal(20, inspector.SoftwareLaunchHistoryRows.Count);
            Assert.True(inspector.HasMoreSoftwareLaunchHistory);
            Assert.Null(
                inspector.SelectedSoftwareLaunchHistoryStatus?.State);

            Guid initialFirstId =
                inspector.SoftwareLaunchHistoryRows[0].LaunchId;
            SoftwareLaunchHistoryStatusFilterOption notStarted =
                inspector.SoftwareLaunchHistoryStatusOptions.Single(
                    option => option.State
                        == SoftwareLaunchLedgerState.NotStarted);
            inspector.SelectedSoftwareLaunchHistoryStatus = notStarted;
            Assert.Equal(
                initialFirstId,
                inspector.SoftwareLaunchHistoryRows[0].LaunchId);
            Assert.DoesNotContain(
                "账本历史状态为",
                inspector.SoftwareLaunchHistoryFilterText);

            await inspector.ApplySoftwareLaunchHistoryStatusFilterCommand
                .ExecuteAsync(null);
            Assert.Equal(20, inspector.SoftwareLaunchHistoryRows.Count);
            Assert.True(inspector.HasMoreSoftwareLaunchHistory);
            Assert.All(
                inspector.SoftwareLaunchHistoryRows,
                row => Assert.Contains("未启动", row.Label));
            Assert.Contains(
                "整个软件包",
                inspector.SoftwareLaunchHistoryFilterText);
            Assert.Contains(
                "未启动",
                inspector.SoftwareLaunchHistoryFilterText);

            inspector.SelectedSoftwareLaunchEntry =
                inspector.SoftwareLaunchEntryRows.Single(
                    row => row.Ordinal == 1);
            await inspector
                .FilterSoftwareLaunchHistoryBySelectedEntryCommand
                .ExecuteAsync(null);
            Assert.Equal(20, inspector.SoftwareLaunchHistoryRows.Count);
            Assert.All(
                inspector.SoftwareLaunchHistoryRows,
                row =>
                {
                    Assert.Equal(1, row.Ordinal);
                    Assert.Contains("未启动", row.Label);
                });
            Assert.Equal(
                SoftwareLaunchLedgerState.NotStarted,
                inspector.SelectedSoftwareLaunchHistoryStatus?.State);
            Assert.Contains(
                "启动项 2",
                inspector.SoftwareLaunchHistoryFilterText);

            await inspector.LoadMoreSoftwareLaunchHistoryCommand
                .ExecuteAsync(null);
            Assert.Equal(23, inspector.SoftwareLaunchHistoryRows.Count);
            Assert.False(inspector.HasMoreSoftwareLaunchHistory);

            Guid newestNotStartedId = LaunchId(699);
            await using (MediaDesktopDbContext context =
                factory.CreateDbContext())
            {
                context.SoftwareLaunchOperations.Add(Operation(
                    firstPackage,
                    newestNotStartedId,
                    launchOrdinal: 1,
                    Now.AddHours(1),
                    SoftwareLaunchLedgerState.NotStarted));
                await context.SaveChangesAsync(
                    TestContext.Current.CancellationToken);
            }
            await inspector.RefreshSoftwareLaunchHistoryCommand
                .ExecuteAsync(null);
            Assert.Equal(20, inspector.SoftwareLaunchHistoryRows.Count);
            Assert.Equal(
                newestNotStartedId,
                inspector.SoftwareLaunchHistoryRows[0].LaunchId);
            Assert.True(inspector.HasMoreSoftwareLaunchHistory);
            Assert.All(
                inspector.SoftwareLaunchHistoryRows,
                row =>
                {
                    Assert.Equal(1, row.Ordinal);
                    Assert.Contains("未启动", row.Label);
                });

            await inspector.ClearSoftwareLaunchHistoryEntryFilterCommand
                .ExecuteAsync(null);
            Assert.Null(inspector.SelectedSoftwareLaunchEntry);
            Assert.Equal(
                SoftwareLaunchLedgerState.NotStarted,
                inspector.SelectedSoftwareLaunchHistoryStatus?.State);
            Assert.Equal(20, inspector.SoftwareLaunchHistoryRows.Count);
            Assert.All(
                inspector.SoftwareLaunchHistoryRows,
                row => Assert.Contains("未启动", row.Label));
            Assert.Contains(
                "整个软件包",
                inspector.SoftwareLaunchHistoryFilterText);
            Assert.Contains(
                "未启动",
                inspector.SoftwareLaunchHistoryFilterText);

            inspector.SelectedSoftwareLaunchEntry =
                inspector.SoftwareLaunchEntryRows.Single(
                    row => row.Ordinal == 1);
            await inspector
                .FilterSoftwareLaunchHistoryBySelectedEntryCommand
                .ExecuteAsync(null);
            Assert.Equal(20, inspector.SoftwareLaunchHistoryRows.Count);
            Assert.All(
                inspector.SoftwareLaunchHistoryRows,
                row => Assert.Equal(1, row.Ordinal));

            await inspector.ClearSoftwareLaunchHistoryStatusFilterCommand
                .ExecuteAsync(null);
            Assert.Null(
                inspector.SelectedSoftwareLaunchHistoryStatus?.State);
            Assert.Equal(1, inspector.SelectedSoftwareLaunchEntry?.Ordinal);
            Assert.Equal(20, inspector.SoftwareLaunchHistoryRows.Count);
            Assert.All(
                inspector.SoftwareLaunchHistoryRows,
                row => Assert.Equal(1, row.Ordinal));
            Assert.Contains(
                inspector.SoftwareLaunchHistoryRows,
                row => row.Label.Contains("已退出", StringComparison.Ordinal));
            Assert.Contains(
                inspector.SoftwareLaunchHistoryRows,
                row => row.Label.Contains("未启动", StringComparison.Ordinal));
            Assert.Contains(
                "启动项 2",
                inspector.SoftwareLaunchHistoryFilterText);
            Assert.DoesNotContain(
                "账本历史状态为",
                inspector.SoftwareLaunchHistoryFilterText);

            inspector.SelectedSoftwareLaunchHistoryStatus =
                inspector.SoftwareLaunchHistoryStatusOptions.Single(
                    option => option.State
                        == SoftwareLaunchLedgerState.CreatedSuspended);
            await inspector.ApplySoftwareLaunchHistoryStatusFilterCommand
                .ExecuteAsync(null);
            Assert.Empty(inspector.SoftwareLaunchHistoryRows);
            Assert.True(inspector.HasLoadedSoftwareLaunchHistory);
            Assert.Equal(
                Visibility.Visible,
                inspector.SoftwareLaunchHistoryEmptyVisibility);
            Assert.Equal(
                Visibility.Collapsed,
                inspector.SoftwareLaunchHistoryStatusVisibility);
            Assert.Contains(
                "当前入口或状态范围",
                inspector.SoftwareLaunchHistoryEmptyText);
            await inspector.ClearSoftwareLaunchHistoryStatusFilterCommand
                .ExecuteAsync(null);
            Assert.NotEmpty(inspector.SoftwareLaunchHistoryRows);
            Assert.Equal(1, inspector.SelectedSoftwareLaunchEntry?.Ordinal);

            inspector.SelectedSoftwareLaunchHistoryStatus = notStarted;
            await inspector.ApplySoftwareLaunchHistoryStatusFilterCommand
                .ExecuteAsync(null);
            Assert.True(await inspector.TryLoadAsync(
                Details(secondPackageId, "Package-B"),
                TestContext.Current.CancellationToken));
            Assert.Null(
                inspector.SelectedSoftwareLaunchHistoryStatus?.State);
            Assert.Null(inspector.SelectedSoftwareLaunchEntry);
            SoftwareLaunchHistoryRowViewModel secondRow =
                Assert.Single(inspector.SoftwareLaunchHistoryRows);
            Assert.Equal(secondPackageLaunchId, secondRow.LaunchId);
            Assert.Contains("正在开始", secondRow.Label);
            Assert.DoesNotContain(
                "账本历史状态为",
                inspector.SoftwareLaunchHistoryFilterText);

            inspector.SelectedSoftwareLaunchHistoryStatus =
                inspector.SoftwareLaunchHistoryStatusOptions.Single(
                    option => option.State
                        == SoftwareLaunchLedgerState.Unknown);
            await inspector.ApplySoftwareLaunchHistoryStatusFilterCommand
                .ExecuteAsync(null);
            Assert.Equal(
                SoftwareLaunchLedgerState.Unknown,
                inspector.SelectedSoftwareLaunchHistoryStatus?.State);
            await inspector.ResetAsync(
                TestContext.Current.CancellationToken);
            Assert.Null(inspector.AssetId);
            Assert.Null(
                inspector.SelectedSoftwareLaunchHistoryStatus?.State);
            Assert.Null(inspector.SelectedSoftwareLaunchEntry);
            Assert.Empty(inspector.SoftwareLaunchHistoryRows);
        }
        finally
        {
            if (Directory.Exists(fixture.FullName))
                Directory.Delete(fixture.FullName, recursive: true);
        }
    }

    [Fact]
    public async Task
        Status_filter_surfaces_a_corrupt_row_and_allows_explicit_retry()
    {
        DirectoryInfo fixture = Directory.CreateTempSubdirectory(
            "tracefold-software-history-status-corrupt-");
        try
        {
            string databasePath = Path.Combine(
                fixture.FullName,
                "media-desktop.db");
            var factory = new ContextFactory(databasePath);
            await using (MediaDesktopDbContext context =
                factory.CreateDbContext())
            {
                await context.Database.MigrateAsync(
                    TestContext.Current.CancellationToken);
            }

            Guid packageId = Guid.Parse(
                "81000000-0000-0000-0000-000000000603");
            var importStore = new EfSoftwareImportStore(
                factory,
                new FixedTimeProvider(Now));
            await SeedCommittedAsync(
                importStore,
                packageId,
                "Corrupt Status Package");
            var catalog = new EfSoftwareLaunchCatalogReader(factory);
            SoftwareLaunchCatalogSnapshot package =
                Assert.IsType<SoftwareLaunchCatalogSnapshot>(
                    await catalog.ReadAsync(
                        packageId,
                        packageId,
                        TestContext.Current.CancellationToken));
            Guid corruptId = LaunchId(900);
            await using (MediaDesktopDbContext context =
                factory.CreateDbContext())
            {
                for (int index = 1; index <= 21; index++)
                {
                    context.SoftwareLaunchOperations.Add(Operation(
                        package,
                        LaunchId(800 + index),
                        launchOrdinal: 0,
                        Now.AddMinutes(index),
                        SoftwareLaunchLedgerState.Exited));
                }
                context.SoftwareLaunchOperations.Add(Operation(
                    package,
                    corruptId,
                    launchOrdinal: 0,
                    Now.AddMinutes(-5),
                    SoftwareLaunchLedgerState.NotStarted));
                await context.SaveChangesAsync(
                    TestContext.Current.CancellationToken);
                string upper =
                    corruptId.ToString("D").ToUpperInvariant();
                await context.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE software_launch_operations
                    SET updated_at_utc = 'not-a-timestamp'
                    WHERE launch_id = {upper};
                    """,
                    TestContext.Current.CancellationToken);
            }

            var store = new EfSoftwareLaunchLedgerStore(factory);
            SoftwareLaunchLedgerException invalidStore =
                await Assert.ThrowsAsync<SoftwareLaunchLedgerException>(
                    () => store.ReadStatusPageAsync(
                        packageId,
                        packageId,
                        SoftwareLaunchLedgerState.NotStarted,
                        maximumRecords: 20,
                        after: null,
                        TestContext.Current.CancellationToken));
            Assert.Equal(
                SoftwareLaunchLedgerErrorCode.StoreContract,
                invalidStore.Code);

            IUiStringProvider strings =
                UiStringTestData.FromResources("zh-Hans");
            var inspector = new LibraryInspectorViewModel(
                new MetadataEditorViewModel(
                    new EmptyMetadataService(),
                    new ImmediateDebounceScheduler(),
                    strings),
                new NoPreviewResolver(),
                softwareCatalog: catalog,
                strings: strings,
                softwareLaunchHistory: store);
            Assert.True(await inspector.TryLoadAsync(
                Details(packageId, "Corrupt-Status"),
                TestContext.Current.CancellationToken));
            Assert.Equal(20, inspector.SoftwareLaunchHistoryRows.Count);
            Assert.All(
                inspector.SoftwareLaunchHistoryRows,
                row => Assert.Contains("已退出", row.Label));

            SoftwareLaunchHistoryStatusFilterOption notStarted =
                inspector.SoftwareLaunchHistoryStatusOptions.Single(
                    option => option.State
                        == SoftwareLaunchLedgerState.NotStarted);
            inspector.SelectedSoftwareLaunchHistoryStatus = notStarted;
            await inspector.ApplySoftwareLaunchHistoryStatusFilterCommand
                .ExecuteAsync(null);
            Assert.Empty(inspector.SoftwareLaunchHistoryRows);
            Assert.True(inspector.HasLoadedSoftwareLaunchHistory);
            Assert.Equal(
                Visibility.Visible,
                inspector.SoftwareLaunchHistoryStatusVisibility);
            Assert.Equal(
                Visibility.Collapsed,
                inspector.SoftwareLaunchHistoryEmptyVisibility);
            Assert.Contains(
                "无法读取",
                inspector.SoftwareLaunchHistoryStatusMessage);

            await using (MediaDesktopDbContext context =
                factory.CreateDbContext())
            {
                string upper =
                    corruptId.ToString("D").ToUpperInvariant();
                await context.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE software_launch_operations
                    SET updated_at_utc =
                        '2026-12-06 11:59:00.0000000+00:00'
                    WHERE launch_id = {upper};
                    """,
                    TestContext.Current.CancellationToken);
            }
            await inspector.ApplySoftwareLaunchHistoryStatusFilterCommand
                .ExecuteAsync(null);
            SoftwareLaunchHistoryRowViewModel repaired =
                Assert.Single(inspector.SoftwareLaunchHistoryRows);
            Assert.Equal(corruptId, repaired.LaunchId);
            Assert.Contains("未启动", repaired.Label);
            Assert.Equal(
                Visibility.Collapsed,
                inspector.SoftwareLaunchHistoryStatusVisibility);
            Assert.Equal(
                Visibility.Collapsed,
                inspector.SoftwareLaunchHistoryEmptyVisibility);
        }
        finally
        {
            if (Directory.Exists(fixture.FullName))
                Directory.Delete(fixture.FullName, recursive: true);
        }
    }

    [Fact]
    public async Task
        Paged_cursor_reaches_null_timestamps_only_inside_the_selected_scope()
    {
        DirectoryInfo fixture = Directory.CreateTempSubdirectory(
            "tracefold-software-history-null-cursor-");
        try
        {
            string databasePath = Path.Combine(
                fixture.FullName,
                "media-desktop.db");
            var factory = new ContextFactory(databasePath);
            await using (MediaDesktopDbContext context =
                factory.CreateDbContext())
            {
                await context.Database.MigrateAsync(
                    TestContext.Current.CancellationToken);
            }

            Guid packageId = Guid.Parse(
                "81000000-0000-0000-0000-000000000604");
            var importStore = new EfSoftwareImportStore(
                factory,
                new FixedTimeProvider(Now));
            await SeedCommittedAsync(
                importStore,
                packageId,
                "Null Cursor Package");
            await AddToolLaunchEntriesAsync(factory, packageId);
            var catalog = new EfSoftwareLaunchCatalogReader(factory);
            SoftwareLaunchCatalogSnapshot package =
                Assert.IsType<SoftwareLaunchCatalogSnapshot>(
                    await catalog.ReadAsync(
                        packageId,
                        packageId,
                        TestContext.Current.CancellationToken));
            DateTimeOffset repairTime = Now.AddDays(-10);
            Guid corruptTargetId = LaunchId(1100);
            Guid corruptOtherStateId = LaunchId(1101);
            Guid corruptOtherEntryId = LaunchId(1102);
            Guid cleanExitedOrdinalOne = LaunchId(1103);
            Guid cleanExitedOrdinalTwo = LaunchId(1104);
            var rows = new List<SoftwareLaunchOperationRow>();
            for (int index = 1; index <= 21; index++)
            {
                rows.Add(Operation(
                    package,
                    LaunchId(1000 + index),
                    launchOrdinal: 1,
                    repairTime.AddSeconds(index),
                    SoftwareLaunchLedgerState.NotStarted));
            }
            rows.Add(Operation(
                package,
                corruptTargetId,
                launchOrdinal: 1,
                repairTime,
                SoftwareLaunchLedgerState.NotStarted));
            rows.Add(Operation(
                package,
                corruptOtherStateId,
                launchOrdinal: 1,
                repairTime.AddSeconds(-1),
                SoftwareLaunchLedgerState.Unknown));
            rows.Add(Operation(
                package,
                corruptOtherEntryId,
                launchOrdinal: 2,
                repairTime.AddSeconds(-2),
                SoftwareLaunchLedgerState.NotStarted));
            rows.Add(Operation(
                package,
                cleanExitedOrdinalOne,
                launchOrdinal: 1,
                repairTime.AddSeconds(30),
                SoftwareLaunchLedgerState.Exited));
            rows.Add(Operation(
                package,
                cleanExitedOrdinalTwo,
                launchOrdinal: 2,
                repairTime.AddSeconds(30),
                SoftwareLaunchLedgerState.Exited));
            await using (MediaDesktopDbContext context =
                factory.CreateDbContext())
            {
                context.SoftwareLaunchOperations.AddRange(rows);
                await context.SaveChangesAsync(
                    TestContext.Current.CancellationToken);
            }

            var store = new EfSoftwareLaunchLedgerStore(factory);
            IUiStringProvider strings =
                UiStringTestData.FromResources("zh-Hans");
            var inspector = new LibraryInspectorViewModel(
                new MetadataEditorViewModel(
                    new EmptyMetadataService(),
                    new ImmediateDebounceScheduler(),
                    strings),
                new NoPreviewResolver(),
                softwareCatalog: catalog,
                strings: strings,
                softwareLaunchHistory: store);
            Assert.True(await inspector.TryLoadAsync(
                Details(packageId, "Null-Cursor"),
                TestContext.Current.CancellationToken));
            inspector.SelectedSoftwareLaunchEntry =
                inspector.SoftwareLaunchEntryRows.Single(
                    row => row.Ordinal == 1);
            await inspector
                .FilterSoftwareLaunchHistoryBySelectedEntryCommand
                .ExecuteAsync(null);
            Assert.Equal(20, inspector.SoftwareLaunchHistoryRows.Count);
            Assert.True(inspector.HasMoreSoftwareLaunchHistory);
            inspector.SelectedSoftwareLaunchHistoryStatus =
                inspector.SoftwareLaunchHistoryStatusOptions.Single(
                    option => option.State
                        == SoftwareLaunchLedgerState.NotStarted);
            await inspector.ApplySoftwareLaunchHistoryStatusFilterCommand
                .ExecuteAsync(null);
            Assert.Equal(20, inspector.SoftwareLaunchHistoryRows.Count);
            Assert.True(inspector.HasMoreSoftwareLaunchHistory);

            await using (MediaDesktopDbContext context =
                factory.CreateDbContext())
            {
                foreach (Guid corruptId in new[]
                    {
                        corruptTargetId,
                        corruptOtherStateId,
                        corruptOtherEntryId
                    })
                {
                    string upper =
                        corruptId.ToString("D").ToUpperInvariant();
                    await context.Database.ExecuteSqlInterpolatedAsync($"""
                        UPDATE software_launch_operations
                        SET updated_at_utc = 'not-a-timestamp'
                        WHERE launch_id = {upper};
                        """,
                        TestContext.Current.CancellationToken);
                }
            }

            SoftwareLaunchHistoryPage firstTarget =
                await store.ReadOrdinalStatusPageAsync(
                    packageId,
                    packageId,
                    launchOrdinal: 1,
                    SoftwareLaunchLedgerState.NotStarted,
                    maximumRecords: 20,
                    after: null,
                    TestContext.Current.CancellationToken);
            Assert.True(firstTarget.HasMore);
            Assert.NotNull(firstTarget.NextCursor);
            Assert.Equal(20, firstTarget.Entries.Count);
            SoftwareLaunchLedgerException nullCursor =
                await Assert.ThrowsAsync<SoftwareLaunchLedgerException>(
                    () => store.ReadOrdinalStatusPageAsync(
                        packageId,
                        packageId,
                        launchOrdinal: 1,
                        SoftwareLaunchLedgerState.NotStarted,
                        maximumRecords: 20,
                        firstTarget.NextCursor,
                        TestContext.Current.CancellationToken));
            Assert.Equal(
                SoftwareLaunchLedgerErrorCode.StoreContract,
                nullCursor.Code);

            SoftwareLaunchHistoryPage cleanStatePage =
                await store.ReadOrdinalStatusPageAsync(
                    packageId,
                    packageId,
                    launchOrdinal: 1,
                    SoftwareLaunchLedgerState.Exited,
                    maximumRecords: 20,
                    after: null,
                    TestContext.Current.CancellationToken);
            Assert.Equal(
                cleanExitedOrdinalOne,
                Assert.Single(cleanStatePage.Entries).LaunchId);
            SoftwareLaunchHistoryPage cleanEntryPage =
                await store.ReadOrdinalStatusPageAsync(
                    packageId,
                    packageId,
                    launchOrdinal: 2,
                    SoftwareLaunchLedgerState.Exited,
                    maximumRecords: 20,
                    after: null,
                    TestContext.Current.CancellationToken);
            Assert.Equal(
                cleanExitedOrdinalTwo,
                Assert.Single(cleanEntryPage.Entries).LaunchId);

            await inspector.LoadMoreSoftwareLaunchHistoryCommand
                .ExecuteAsync(null);
            Assert.Equal(20, inspector.SoftwareLaunchHistoryRows.Count);
            Assert.True(inspector.HasMoreSoftwareLaunchHistory);
            Assert.Equal(
                Visibility.Visible,
                inspector.SoftwareLaunchHistoryStatusVisibility);
            Assert.Contains(
                "无法读取",
                inspector.SoftwareLaunchHistoryStatusMessage);
            Assert.True(
                inspector.LoadMoreSoftwareLaunchHistoryCommand
                    .CanExecute(null));

            string repaired = repairTime
                .ToUniversalTime()
                .ToString(
                    "yyyy-MM-dd HH:mm:ss.FFFFFFFzzz",
                    System.Globalization.CultureInfo.InvariantCulture);
            await using (MediaDesktopDbContext context =
                factory.CreateDbContext())
            {
                string upper =
                    corruptTargetId.ToString("D").ToUpperInvariant();
                await context.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE software_launch_operations
                    SET updated_at_utc = {repaired}
                    WHERE launch_id = {upper};
                    """,
                    TestContext.Current.CancellationToken);
            }
            await inspector.LoadMoreSoftwareLaunchHistoryCommand
                .ExecuteAsync(null);
            Assert.Equal(22, inspector.SoftwareLaunchHistoryRows.Count);
            Assert.False(inspector.HasMoreSoftwareLaunchHistory);
            Assert.Equal(
                Visibility.Collapsed,
                inspector.SoftwareLaunchHistoryStatusVisibility);
            Assert.Equal(
                corruptTargetId,
                inspector.SoftwareLaunchHistoryRows[^1].LaunchId);
            Assert.All(
                inspector.SoftwareLaunchHistoryRows,
                row =>
                {
                    Assert.Equal(1, row.Ordinal);
                    Assert.Contains("未启动", row.Label);
                });
        }
        finally
        {
            if (Directory.Exists(fixture.FullName))
                Directory.Delete(fixture.FullName, recursive: true);
        }
    }

    [Fact]
    public async Task Inspector_loads_older_history_and_refresh_resets_to_first_page()
    {
        DirectoryInfo fixture = Directory.CreateTempSubdirectory(
            "tracefold-software-history-inspector-page-");
        try
        {
            string databasePath = Path.Combine(
                fixture.FullName,
                "media-desktop.db");
            var factory = new ContextFactory(databasePath);
            await using (MediaDesktopDbContext context =
                factory.CreateDbContext())
            {
                await context.Database.MigrateAsync(
                    TestContext.Current.CancellationToken);
            }

            Guid packageId = Guid.Parse(
                "81000000-0000-0000-0000-000000000203");
            var importStore = new EfSoftwareImportStore(
                factory,
                new FixedTimeProvider(Now));
            await SeedCommittedAsync(
                importStore,
                packageId,
                "Paged inspector package");
            var catalog = new EfSoftwareLaunchCatalogReader(factory);
            SoftwareLaunchCatalogSnapshot package =
                Assert.IsType<SoftwareLaunchCatalogSnapshot>(
                    await catalog.ReadAsync(
                        packageId,
                        packageId,
                        TestContext.Current.CancellationToken));
            var ledger = new EfSoftwareLaunchLedgerStore(factory);
            await using (MediaDesktopDbContext context =
                factory.CreateDbContext())
            {
                for (int index = 1; index <= 23; index++)
                {
                    context.SoftwareLaunchOperations.Add(
                        Operation(
                            package,
                            LaunchId(index),
                            launchOrdinal: 0,
                            Now.AddSeconds(index)));
                }
                await context.SaveChangesAsync(
                    TestContext.Current.CancellationToken);
            }

            IUiStringProvider strings =
                UiStringTestData.FromResources("zh-Hans");
            var inspector = new LibraryInspectorViewModel(
                new MetadataEditorViewModel(
                    new EmptyMetadataService(),
                    new ImmediateDebounceScheduler(),
                    strings),
                new NoPreviewResolver(),
                softwareCatalog: catalog,
                strings: strings,
                softwareLaunchHistory: ledger);
            Assert.True(await inspector.TryLoadAsync(
                Details(packageId, "Cursor-Inspector"),
                TestContext.Current.CancellationToken));
            Assert.Equal(20, inspector.SoftwareLaunchHistoryRows.Count);
            Assert.True(inspector.HasMoreSoftwareLaunchHistory);
            Assert.Equal(
                Visibility.Visible,
                inspector.SoftwareLaunchHistoryLoadMoreVisibility);

            await inspector.LoadMoreSoftwareLaunchHistoryCommand.ExecuteAsync(
                null);
            Assert.Equal(23, inspector.SoftwareLaunchHistoryRows.Count);
            Assert.False(inspector.HasMoreSoftwareLaunchHistory);
            Assert.Equal(
                Visibility.Collapsed,
                inspector.SoftwareLaunchHistoryLoadMoreVisibility);

            await using (MediaDesktopDbContext context =
                factory.CreateDbContext())
            {
                context.SoftwareLaunchOperations.Add(
                    Operation(
                        package,
                        LaunchId(24),
                        launchOrdinal: 0,
                        Now.AddMinutes(1)));
                await context.SaveChangesAsync(
                    TestContext.Current.CancellationToken);
            }
            await inspector.RefreshSoftwareLaunchHistoryCommand.ExecuteAsync(
                null);
            Assert.Equal(20, inspector.SoftwareLaunchHistoryRows.Count);
            Assert.Equal(
                LaunchId(24),
                inspector.SoftwareLaunchHistoryRows[0].LaunchId);
            Assert.True(inspector.HasMoreSoftwareLaunchHistory);
            Assert.Equal(
                Visibility.Visible,
                inspector.SoftwareLaunchHistoryLoadMoreVisibility);
        }
        finally
        {
            if (Directory.Exists(fixture.FullName))
                Directory.Delete(fixture.FullName, recursive: true);
        }
    }

    [Fact]
    public async Task Production_legacy_host_injects_history_into_the_real_inspector()
    {
        DirectoryInfo fixture = Directory.CreateTempSubdirectory(
            "tracefold-software-history-host-");
        ILegacyWriterSession? session = null;
        try
        {
            string root = fixture.FullName;
            string namespaceDirectory = Path.Combine(
                root,
                "registry");
            string legacyRoot = Directory.CreateDirectory(
                Path.Combine(root, "legacy")).FullName;
            string inbox = Directory.CreateDirectory(
                Path.Combine(legacyRoot, "inbox")).FullName;
            string library = Directory.CreateDirectory(
                Path.Combine(legacyRoot, "library")).FullName;
            string work = Directory.CreateDirectory(
                Path.Combine(legacyRoot, "work")).FullName;
            string logs = Directory.CreateDirectory(
                Path.Combine(legacyRoot, "logs")).FullName;
            string databasePath = Path.Combine(
                legacyRoot,
                "media-desktop.db");
            var factory = new ContextFactory(databasePath);
            await using (MediaDesktopDbContext context =
                factory.CreateDbContext())
            {
                await context.Database.MigrateAsync(
                    TestContext.Current.CancellationToken);
            }
            await new EfDirectorySettingsStore(factory).SaveAsync(
                new LibraryFolders(inbox, library, work),
                TestContext.Current.CancellationToken);

            Guid packageId = Guid.Parse(
                "81000000-0000-0000-0000-000000000301");
            var importStore = new EfSoftwareImportStore(
                factory,
                new FixedTimeProvider(Now));
            await SeedCommittedAsync(
                importStore,
                packageId,
                "Host History Package");
            var catalog = new EfSoftwareLaunchCatalogReader(factory);
            SoftwareLaunchCatalogSnapshot snapshot =
                Assert.IsType<SoftwareLaunchCatalogSnapshot>(
                    await catalog.ReadAsync(
                        packageId,
                        packageId,
                        TestContext.Current.CancellationToken));
            SoftwareLaunchPlan plan = SoftwareLaunchPlanner.Create(
                snapshot,
                new(
                    packageId,
                    packageId,
                    snapshot.MetadataVersion,
                    snapshot.LifecycleVersion,
                    LaunchOrdinal: 0));
            Guid launchId = Guid.Parse(
                "84000000-0000-4000-8000-000000000301");
            var ledger = new EfSoftwareLaunchLedgerStore(factory);
            SoftwareLaunchLedgerIntent intent =
                SoftwareLaunchLedgerIntent.FromPlan(launchId, plan);
            await ledger.RecordStartingAsync(
                new(intent, Now.AddMinutes(-1)),
                TestContext.Current.CancellationToken);
            await ledger.AppendTransitionAsync(
                new SoftwareLaunchNotStartedTransition(
                    Guid.NewGuid(),
                    launchId,
                    ExpectedRevision: 0,
                    Now,
                    new SoftwareLaunchNoProcessCreatedEvidence(
                        Guid.NewGuid(),
                        launchId,
                        intent.ConfigFingerprint,
                        SoftwareLaunchNotStartedReason
                            .CancelledBeforeProcessCreation)),
                TestContext.Current.CancellationToken);

            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            string userScope = identity.User?.Value
                ?? throw new InvalidOperationException(
                    "The test Windows identity has no user SID.");
            var resolver = new Win32RootIdentityResolver();
            var coordinator = new JsonRootClaimCoordinator(
                new SpaceRegistryLocation(namespaceDirectory, userScope),
                resolver,
                Guid.NewGuid());
            session = await coordinator.BeginLegacyStartupAsync(
                legacyRoot,
                TestContext.Current.CancellationToken);
            var paths = new AppDataPaths(
                legacyRoot,
                databasePath,
                logs,
                work);
            var preferences = new UiPreferencesRuntime(
                new SessionUiPreferencesStore(paths));
            using IHost host = DesktopCompositionRoot.BuildHost(
                paths,
                coordinator,
                session,
                preferences,
                uiDispatcher: new ImmediateDispatcher());

            LibraryInspectorViewModel inspector =
                host.Services.GetRequiredService<
                    LibraryInspectorViewModel>();
            Assert.Same(
                inspector,
                host.Services.GetRequiredService<
                    LibraryViewModel>().Inspector);
            Assert.True(await inspector.TryLoadAsync(
                Details(packageId, "Host-History"),
                TestContext.Current.CancellationToken));

            SoftwareLaunchHistoryRowViewModel row =
                Assert.Single(inspector.SoftwareLaunchHistoryRows);
            Assert.Equal(launchId, row.LaunchId);
            Assert.Contains("未启动", row.Label);
            Assert.Equal(
                Visibility.Collapsed,
                inspector.SoftwareLaunchHistoryStatusVisibility);
        }
        finally
        {
            if (session is not null)
            {
                try
                {
                    await session.CompleteDrainAsync(
                        CancellationToken.None);
                }
                finally
                {
                    await session.DisposeAsync();
                }
            }
            if (Directory.Exists(fixture.FullName))
                Directory.Delete(fixture.FullName, recursive: true);
        }
    }

    [Fact]
    public async Task Production_managed_host_injects_history_into_the_real_inspector()
    {
        DirectoryInfo fixture = Directory.CreateTempSubdirectory(
            "tracefold-software-history-managed-host-");
        try
        {
            string spaces = Directory.CreateDirectory(
                Path.Combine(fixture.FullName, "spaces")).FullName;
            string registry = Path.Combine(
                fixture.FullName,
                "registry");
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            string userScope = identity.User?.Value
                ?? throw new InvalidOperationException(
                    "The test Windows identity has no user SID.");
            var resolver = new Win32RootIdentityResolver();
            var coordinator = new JsonRootClaimCoordinator(
                new SpaceRegistryLocation(registry, userScope),
                resolver,
                Guid.NewGuid());
            ManagedSpaceCreationResult created =
                await new ManagedSpaceCreationService(
                    coordinator,
                    resolver).CreateAsync(
                    new ManagedSpaceCreationRequest(
                        "Managed launch history",
                        spaces,
                        "managed-launch-history",
                        ManagedSpaceNamespaceIntent
                            .BootstrapNewNamespace),
                    TestContext.Current.CancellationToken);
            Assert.True(created.Ready);

            var factory = new ContextFactory(
                created.Paths.DatabasePath);
            Guid packageId = Guid.Parse(
                "81000000-0000-0000-0000-000000000401");
            var importStore = new EfSoftwareImportStore(
                factory,
                new FixedTimeProvider(Now));
            await SeedCommittedAsync(
                importStore,
                packageId,
                "Managed Host History Package");
            var catalog = new EfSoftwareLaunchCatalogReader(factory);
            SoftwareLaunchCatalogSnapshot snapshot =
                Assert.IsType<SoftwareLaunchCatalogSnapshot>(
                    await catalog.ReadAsync(
                        packageId,
                        packageId,
                        TestContext.Current.CancellationToken));
            SoftwareLaunchPlan plan = SoftwareLaunchPlanner.Create(
                snapshot,
                new(
                    packageId,
                    packageId,
                    snapshot.MetadataVersion,
                    snapshot.LifecycleVersion,
                    LaunchOrdinal: 0));
            Guid launchId = Guid.Parse(
                "84000000-0000-4000-8000-000000000401");
            var ledger = new EfSoftwareLaunchLedgerStore(factory);
            SoftwareLaunchLedgerIntent intent =
                SoftwareLaunchLedgerIntent.FromPlan(
                    launchId,
                    plan);
            await ledger.RecordStartingAsync(
                new(intent, Now.AddMinutes(-1)),
                TestContext.Current.CancellationToken);
            await ledger.AppendTransitionAsync(
                new SoftwareLaunchNotStartedTransition(
                    Guid.NewGuid(),
                    launchId,
                    ExpectedRevision: 0,
                    Now,
                    new SoftwareLaunchNoProcessCreatedEvidence(
                        Guid.NewGuid(),
                        launchId,
                        intent.ConfigFingerprint,
                        SoftwareLaunchNotStartedReason
                            .CancelledBeforeProcessCreation)),
                TestContext.Current.CancellationToken);

            SpaceContext resolved =
                await coordinator.ResolveRegisteredReadyAsync(
                    created.SpaceId,
                    TestContext.Current.CancellationToken);
            await using ManagedSpaceLaunchSession session =
                await ManagedSpaceLaunchSession
                    .AcquireResolvedPrimaryAsync(
                        DesktopLaunchOptions.Managed(created.SpaceId),
                        resolved,
                        coordinator,
                        TestContext.Current.CancellationToken);
            var preferences = new UiPreferencesRuntime(
                new SessionUiPreferencesStore(session.Paths));
            MethodInfo buildHostCore = typeof(DesktopCompositionRoot)
                .GetMethod(
                    "BuildHostCore",
                    BindingFlags.NonPublic | BindingFlags.Static)
                ?? throw new InvalidOperationException(
                    "The production host composition core is unavailable.");
            using IHost host = Assert.IsAssignableFrom<IHost>(
                buildHostCore.Invoke(
                    null,
                    [
                        session.Paths,
                        preferences,
                        session.Lease,
                        coordinator,
                        null,
                        null,
                        null,
                        null,
                        null,
                        new ImmediateDispatcher()
                    ]));

            Assert.IsType<EfSoftwareLaunchLedgerStore>(
                host.Services.GetRequiredService<
                    ISoftwareLaunchHistoryReader>());
            LibraryInspectorViewModel inspector =
                host.Services.GetRequiredService<
                    LibraryInspectorViewModel>();
            Assert.Same(
                inspector,
                host.Services.GetRequiredService<
                    LibraryViewModel>().Inspector);
            Assert.True(await inspector.TryLoadAsync(
                Details(packageId, "Managed-Host-History"),
                TestContext.Current.CancellationToken));

            SoftwareLaunchHistoryRowViewModel row =
                Assert.Single(inspector.SoftwareLaunchHistoryRows);
            Assert.Equal(launchId, row.LaunchId);
            Assert.StartsWith("启动项 1 · ", row.Label);
            Assert.Contains("未启动", row.Label);
            Assert.Equal(
                "启动项 1 · bin/app.exe",
                Assert.Single(
                    inspector.SoftwareLaunchEntryRows).Label);
        }
        finally
        {
            if (Directory.Exists(fixture.FullName))
                Directory.Delete(fixture.FullName, recursive: true);
        }
    }

    private static SoftwareLaunchOperationRow Operation(
        SoftwareLaunchCatalogSnapshot package,
        Guid launchId,
        int launchOrdinal,
        DateTimeOffset updatedAtUtc,
        SoftwareLaunchLedgerState state =
            SoftwareLaunchLedgerState.Starting)
    {
        var row = new SoftwareLaunchOperationRow
        {
            LaunchId = launchId,
            PackageId = package.PackageId,
            MediaAssetId = package.MediaAssetId,
            ImportOperationId = package.ImportOperationId,
            PublicationId = package.PublicationId,
            LaunchOrdinal = launchOrdinal,
            MetadataVersion = package.MetadataVersion,
            LifecycleVersion = package.LifecycleVersion,
            ConfigFingerprint = new string('E', 64),
            ImportFingerprint = package.IntentFingerprint,
            RelativePayloadPath = package.RelativePayloadPath,
            PayloadSha256 = package.PayloadSha256,
            PayloadVersion = package.PayloadVersion,
            RelativeExecutablePath =
                package.RelativePayloadPath + "/bin/app.exe",
            ExecutableLength = 3,
            ExecutableSha256 = new string('B', 64),
            State = state,
            Revision = state == SoftwareLaunchLedgerState.Starting
                ? 0
                : 1,
            CreatedAtUtc = updatedAtUtc.AddMinutes(-1),
            UpdatedAtUtc = updatedAtUtc
        };
        switch (state)
        {
            case SoftwareLaunchLedgerState.Starting:
                break;
            case SoftwareLaunchLedgerState.CreatedSuspended:
                row.ProcessId = 4242;
                row.ProcessCreationTimeUtcFileTime = 638000000000000000;
                row.JobReference = "synthetic-job";
                break;
            case SoftwareLaunchLedgerState.Running:
                break;
            case SoftwareLaunchLedgerState.Unknown:
                row.ReasonCode = "synthetic.unknown";
                break;
            case SoftwareLaunchLedgerState.Exited:
                row.TreeExitEvidenceId = Guid.NewGuid();
                row.TreeExitEvidenceLaunchId = launchId;
                row.TreeExitEvidenceConfigFingerprint =
                    row.ConfigFingerprint;
                row.TreeExitCode = 0;
                break;
            case SoftwareLaunchLedgerState.NotStarted:
                row.NoProcessEvidenceId = Guid.NewGuid();
                row.NoProcessEvidenceLaunchId = launchId;
                row.NoProcessEvidenceConfigFingerprint =
                    row.ConfigFingerprint;
                row.NoProcessReason =
                    SoftwareLaunchNotStartedReason
                        .RejectedBeforeProcessCreation;
                break;
            default:
                throw new InvalidOperationException(
                    "Unexpected synthetic launch state.");
        }
        return row;
    }

    private static Guid LaunchId(int ordinal) =>
        Guid.Parse(
            "83000000-0000-4000-8000-"
            + ordinal.ToString("D12", System.Globalization.CultureInfo.InvariantCulture));

    private static Guid TieLaunchId(int ordinal) =>
        Guid.Parse(
            "85000000-0000-4000-8000-000000000A"
            + ordinal.ToString(
                "D2",
                System.Globalization.CultureInfo.InvariantCulture));

    private static async Task AddToolLaunchEntriesAsync(
        IDbContextFactory<MediaDesktopDbContext> factory,
        Guid packageId)
    {
        await using MediaDesktopDbContext context =
            factory.CreateDbContext();
        context.SoftwarePackageEntries.AddRange(
            new SoftwarePackageEntryRow
            {
                AssetId = packageId,
                RawOrdinal = 2,
                RelativePath = "tool-a/tool.exe",
                CollisionKey = "TOOL-A/TOOL.EXE",
                Kind = SoftwareEntryKind.File,
                Length = 3,
                Sha256 = new string('B', 64)
            },
            new SoftwarePackageEntryRow
            {
                AssetId = packageId,
                RawOrdinal = 3,
                RelativePath = "tool-b/tool.exe",
                CollisionKey = "TOOL-B/TOOL.EXE",
                Kind = SoftwareEntryKind.File,
                Length = 3,
                Sha256 = new string('B', 64)
            });
        context.SoftwareLaunchEntries.AddRange(
            new SoftwareLaunchEntryRow
            {
                AssetId = packageId,
                Ordinal = 1,
                RelativeFile = "tool-a/tool.exe",
                ArgumentsJson = "[]",
                RelativeWorkingDirectory = "tool-a"
            },
            new SoftwareLaunchEntryRow
            {
                AssetId = packageId,
                Ordinal = 2,
                RelativeFile = "tool-b/tool.exe",
                ArgumentsJson = "[]",
                RelativeWorkingDirectory = "tool-b"
            });
        await context.SaveChangesAsync(
            TestContext.Current.CancellationToken);
    }

    private static async Task SeedCommittedAsync(
        EfSoftwareImportStore store,
        Guid packageId,
        string displayName)
    {
        SoftwareImportIntent intent = Intent(
            Guid.NewGuid(),
            packageId,
            displayName);
        await store.PrepareImportAsync(
            intent,
            TestContext.Current.CancellationToken);
        SoftwareStagingAssociation association = Association(intent);
        await store.RecordStagingAssociationAsync(
            intent.ImportOperationId,
            association,
            TestContext.Current.CancellationToken);
        SoftwarePublicationTargetBinding target =
            Target(association, intent);
        await store.RecordPublicationTargetAsync(
            intent.ImportOperationId,
            target,
            TestContext.Current.CancellationToken);
        _ = await store.CommitPublishedAsync(
            intent.ImportOperationId,
            Published(target),
            TestContext.Current.CancellationToken);
    }

    private static SoftwareImportIntent Intent(
        Guid importId,
        Guid packageId,
        string displayName)
    {
        SoftwarePackageEntry[] entries =
        [
            new("bin", SoftwareEntryKind.Directory, 0),
            new(
                "bin/app.exe",
                SoftwareEntryKind.File,
                3,
                new string('B', 64))
        ];
        var source = new SoftwarePackagePreview(
            SoftwarePackageSourceKind.Directory,
            Path.Combine(
                Path.GetTempPath(),
                "tracefold-software-source-"
                + packageId.ToString("N")),
            null,
            null,
            entries,
            totalFileBytes: 3,
            totalCompressedBytes: 0,
            inventorySha256: new string('C', 64));
        var request = new SoftwarePackageImportRequest(
            importId,
            source,
            displayName,
            [
                new SoftwareLaunchEntry(
                    "bin/app.exe",
                    ["secret-argument"],
                    "bin")
            ]);
        return SoftwareImportIntent.Create(request, packageId);
    }

    private static SoftwareStagingAssociation Association(
        SoftwareImportIntent intent)
    {
        Guid operationId = Guid.NewGuid();
        string operationRoot = Path.Combine(
            Path.GetTempPath(),
            "tracefold-stage",
            operationId.ToString("N"));
        var rootIdentity = new RootIdentity(
            0x1234,
            new string('D', 32));
        var ancestor = new RootIdentity(
            0x1234,
            new string('E', 32));
        var payloadIdentity = new RootIdentity(
            0x1234,
            new string('F', 32));
        var root = new RootIdentitySnapshot(
            rootIdentity,
            operationRoot,
            [ancestor],
            ancestryVerified: true);
        return new(
            operationId,
            root,
            payloadIdentity,
            Path.Combine(operationRoot, "payload"),
            intent.Payload.Source,
            intent.Payload);
    }

    private static SoftwarePublicationTargetBinding Target(
        SoftwareStagingAssociation association,
        SoftwareImportIntent intent)
    {
        Guid publicationId = Guid.NewGuid();
        string container =
            ".tracefold-software-publication-"
            + publicationId.ToString("N");
        return new(
            association.OperationId,
            publicationId,
            new RootIdentity(
                0x1234,
                new string('A', 32)),
            association.PayloadIdentity,
            container,
            container + "/payload",
            intent.Payload.PayloadSha256,
            Now);
    }

    private static SoftwarePublishedBinding Published(
        SoftwarePublicationTargetBinding target) =>
        new(
            target,
            target.ExpectedPayloadIdentity,
            target.PlannedPayloadRelativePath,
            Now.AddSeconds(1));

    private static LibraryAssetDetailsDto Details(
        Guid assetId,
        string actualFilename)
    {
        const string displayName = "Same Horizon Package";
        var card = new LibraryAssetDto(
            assetId,
            displayName,
            actualFilename,
            MediaKind.Software,
            Now,
            MetadataVersion: 0,
            LifecycleVersion: 1,
            LifecycleState: LibraryLifecycleState.Active,
            EntryKind: LibraryAssetEntryKind.SoftwarePackage,
            StorageRoot: LibraryStorageRoot.Software);
        var owner = new MetadataOwner(
            MetadataOwnerKind.MediaAsset,
            assetId);
        return new LibraryAssetDetailsDto(
            card,
            new MetadataDocument(
                owner,
                displayName,
                [],
                null,
                [],
                0),
            Size: 3,
            Sha256: new string('B', 64));
    }

    private sealed class FailOnceOrdinalStatusHistoryReader(
        EfSoftwareLaunchLedgerStore inner)
        : ISoftwareLaunchHistoryPagedReader,
          ISoftwareLaunchHistoryOrdinalPagedReader,
          ISoftwareLaunchHistoryStatusPagedReader
    {
        private readonly List<SoftwareLaunchHistoryCursor>
            _afterCursorRequests = [];
        private readonly object _gate = new();

        public bool FailNextAfterCursor { get; set; }

        public IReadOnlyList<SoftwareLaunchHistoryCursor> AfterCursorRequests
        {
            get
            {
                lock (_gate)
                    return _afterCursorRequests.ToArray();
            }
        }

        public Task<SoftwareLaunchHistoryObservation> ReadRecentAsync(
            Guid packageId,
            Guid mediaAssetId,
            int maximumRecords,
            CancellationToken cancellationToken) =>
            inner.ReadRecentAsync(
                packageId,
                mediaAssetId,
                maximumRecords,
                cancellationToken);

        public Task<SoftwareLaunchHistoryPage> ReadPageAsync(
            Guid packageId,
            Guid mediaAssetId,
            int maximumRecords,
            SoftwareLaunchHistoryCursor? after,
            CancellationToken cancellationToken) =>
            inner.ReadPageAsync(
                packageId,
                mediaAssetId,
                maximumRecords,
                after,
                cancellationToken);

        public Task<SoftwareLaunchHistoryPage> ReadOrdinalPageAsync(
            Guid packageId,
            Guid mediaAssetId,
            int launchOrdinal,
            int maximumRecords,
            SoftwareLaunchHistoryCursor? after,
            CancellationToken cancellationToken) =>
            inner.ReadOrdinalPageAsync(
                packageId,
                mediaAssetId,
                launchOrdinal,
                maximumRecords,
                after,
                cancellationToken);

        public Task<SoftwareLaunchHistoryPage> ReadStatusPageAsync(
            Guid packageId,
            Guid mediaAssetId,
            SoftwareLaunchLedgerState state,
            int maximumRecords,
            SoftwareLaunchHistoryCursor? after,
            CancellationToken cancellationToken) =>
            inner.ReadStatusPageAsync(
                packageId,
                mediaAssetId,
                state,
                maximumRecords,
                after,
                cancellationToken);

        public async Task<SoftwareLaunchHistoryPage>
            ReadOrdinalStatusPageAsync(
                Guid packageId,
                Guid mediaAssetId,
                int launchOrdinal,
                SoftwareLaunchLedgerState state,
                int maximumRecords,
                SoftwareLaunchHistoryCursor? after,
                CancellationToken cancellationToken)
        {
            if (after is not null)
            {
                lock (_gate)
                    _afterCursorRequests.Add(after);
                if (FailNextAfterCursor)
                {
                    FailNextAfterCursor = false;
                    throw new InvalidOperationException(
                        "Synthetic older tie page failure.");
                }
            }
            return await inner.ReadOrdinalStatusPageAsync(
                packageId,
                mediaAssetId,
                launchOrdinal,
                state,
                maximumRecords,
                after,
                cancellationToken);
        }
    }

    private sealed class ContextFactory(string databasePath) :
        IDbContextFactory<MediaDesktopDbContext>
    {
        public MediaDesktopDbContext CreateDbContext() =>
            new(
                new DbContextOptionsBuilder<MediaDesktopDbContext>()
                    .UseSqlite(
                        new SqliteConnectionStringBuilder
                        {
                            DataSource = databasePath,
                            Pooling = false
                        }.ToString())
                    .Options);

        public Task<MediaDesktopDbContext> CreateDbContextAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(CreateDbContext());
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset now)
        : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class EmptyMetadataService : IMetadataEditorService
    {
        public Task<MetadataDocument?> LoadAsync(
            MetadataOwner owner,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<MetadataDocument?>(
                new MetadataDocument(owner, "metadata", [], null, [], 0));
        }

        public Task<MetadataSaveResult> SaveAsync(
            MetadataOwner owner,
            MetadataUpdate update,
            CancellationToken cancellationToken)
        {
            _ = owner;
            _ = update;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(
                new MetadataSaveResult(true, 1, null));
        }
    }

    private sealed class NoPreviewResolver : IMediaPreviewResolver
    {
        public Task<PreviewDescriptor> ResolveAsync(
            MetadataOwner owner,
            CancellationToken cancellationToken)
        {
            _ = owner;
            cancellationToken.ThrowIfCancellationRequested();
            throw new InvalidOperationException(
                "Software must not request a media preview.");
        }
    }

    private sealed class ImmediateDebounceScheduler : IDebounceScheduler
    {
        public Task DelayAsync(
            TimeSpan delay,
            CancellationToken cancellationToken)
        {
            _ = delay;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }
    }

    private sealed class ImmediateDispatcher : IUiDispatcher
    {
        public void Enqueue(Action callback) => callback();
    }
}
