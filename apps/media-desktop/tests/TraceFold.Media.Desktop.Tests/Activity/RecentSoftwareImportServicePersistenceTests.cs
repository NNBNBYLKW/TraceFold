using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Activity;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Software;
using TraceFold.Media.Application.Software.Import;
using TraceFold.Media.Infrastructure.Persistence;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Activity;

public sealed class RecentSoftwareImportServicePersistenceTests
{
    private readonly ITestOutputHelper _output;

    public RecentSoftwareImportServicePersistenceTests(
        ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public async Task Empty_database_returns_an_empty_successful_projection()
    {
        await using SqliteFixture fixture =
            await SqliteFixture.CreateAsync();
        var service = new EfRecentSoftwareImportService(
            fixture.ReadOnlyFactory);

        RecentSoftwareImportSnapshot snapshot =
            await service.ReadRecentAsync(
                TestContext.Current.CancellationToken);

        Assert.Empty(snapshot.Rows);
        Assert.False(snapshot.HasMore);
    }

    [Fact]
    public async Task Rows_keep_status_error_and_missing_name_as_separate_facts()
    {
        await using SqliteFixture fixture =
            await SqliteFixture.CreateAsync();
        Guid committedId = Guid.NewGuid();
        Guid committedPackageId = Guid.NewGuid();
        await fixture.AddOperationAsync(
            committedId,
            committedPackageId,
            SoftwareImportState.Committed,
            SoftwareImportCommitKnowledge.Confirmed,
            DateTimeOffset.Parse("2026-11-25T12:00:00Z"),
            committedAtUtc:
                DateTimeOffset.Parse("2026-11-25T12:01:00Z"));
        await fixture.AddCommittedAssetAsync(
            committedId,
            committedPackageId,
            displayName: "Imported package",
            actualFilename: "Imported package.zip");
        Guid blockedId = Guid.NewGuid();
        await fixture.AddOperationAsync(
            blockedId,
            Guid.NewGuid(),
            SoftwareImportState.Blocked,
            SoftwareImportCommitKnowledge.NotAttempted,
            DateTimeOffset.Parse("2026-11-25T11:00:00Z"),
            errorCode: "software.import.failed");
        Guid unconfirmedId = Guid.NewGuid();
        await fixture.AddOperationAsync(
            unconfirmedId,
            Guid.NewGuid(),
            SoftwareImportState.Committed,
            SoftwareImportCommitKnowledge.Unknown,
            DateTimeOffset.Parse("2026-11-25T10:00:00Z"));
        Guid nonTerminalId = Guid.NewGuid();
        Guid collidingPackageId = Guid.NewGuid();
        await fixture.AddOperationAsync(
            nonTerminalId,
            collidingPackageId,
            SoftwareImportState.Prepared,
            SoftwareImportCommitKnowledge.NotAttempted,
            DateTimeOffset.Parse("2026-11-25T09:00:00Z"));
        await fixture.AddAssetOnlyAsync(
            collidingPackageId,
            displayName: "Unrelated asset",
            actualFilename: "unrelated.zip");
        var service = new EfRecentSoftwareImportService(
            fixture.ReadOnlyFactory);

        RecentSoftwareImportSnapshot snapshot =
            await service.ReadRecentAsync(
                TestContext.Current.CancellationToken);

        RecentSoftwareImportRow committed =
            snapshot.Rows.Single(row => row.ImportOperationId == committedId);
        Assert.Equal(
            RecentSoftwareImportResultState.CommittedConfirmed,
            committed.ResultState);
        Assert.Equal("Imported package", committed.RegisteredDisplayName);
        Assert.Equal(
            committedPackageId,
            committed.NavigableLibraryAssetId);
        Assert.Empty(committed.IssueCodes);
        RecentSoftwareImportRow blocked =
            snapshot.Rows.Single(row => row.ImportOperationId == blockedId);
        Assert.Equal(
            RecentSoftwareImportResultState.Blocked,
            blocked.ResultState);
        Assert.Equal("software.import.failed", blocked.ErrorCode);
        Assert.Null(blocked.RegisteredDisplayName);
        RecentSoftwareImportRow unconfirmed =
            snapshot.Rows.Single(row => row.ImportOperationId == unconfirmedId);
        Assert.Equal(
            RecentSoftwareImportResultState.Unconfirmed,
            unconfirmed.ResultState);
        RecentSoftwareImportRow nonTerminal =
            snapshot.Rows.Single(row => row.ImportOperationId == nonTerminalId);
        Assert.Equal(
            RecentSoftwareImportResultState.NonTerminal,
            nonTerminal.ResultState);
        Assert.Null(nonTerminal.RegisteredDisplayName);
        Assert.Null(nonTerminal.NavigableLibraryAssetId);
        Assert.Equal(
            new[]
            {
                committedId,
                blockedId,
                unconfirmedId,
                nonTerminalId
            },
            snapshot.Rows.Select(row => row.ImportOperationId!.Value));
    }

    [Fact]
    public async Task Source_cleanup_state_and_reliable_source_kind_come_from_persisted_rows()
    {
        await using SqliteFixture fixture =
            await SqliteFixture.CreateAsync();
        DateTimeOffset now =
            DateTimeOffset.Parse("2026-11-25T12:00:00Z");
        Guid declinedDirectoryId = Guid.NewGuid();
        Guid declinedDirectoryAssetId = Guid.NewGuid();
        await fixture.AddOperationAsync(
            declinedDirectoryId,
            declinedDirectoryAssetId,
            SoftwareImportState.Committed,
            SoftwareImportCommitKnowledge.Confirmed,
            now,
            committedAtUtc: now.AddMinutes(1),
            sourceCleanupState:
                SoftwareSourceCleanupState.Declined);
        await fixture.AddCommittedAssetAsync(
            declinedDirectoryId,
            declinedDirectoryAssetId,
            displayName: "Directory package",
            actualFilename: "directory-package",
            sourceKind: SoftwarePackageSourceKind.Directory);
        Guid zipId = Guid.NewGuid();
        Guid zipAssetId = Guid.NewGuid();
        await fixture.AddOperationAsync(
            zipId,
            zipAssetId,
            SoftwareImportState.Committed,
            SoftwareImportCommitKnowledge.Confirmed,
            now.AddMinutes(2),
            committedAtUtc: now.AddMinutes(3),
            sourceCleanupState: SoftwareSourceCleanupState.Kept);
        await fixture.AddCommittedAssetAsync(
            zipId,
            zipAssetId,
            displayName: "ZIP package",
            actualFilename: "package.zip",
            sourceKind: SoftwarePackageSourceKind.ZipArchive);
        Guid failedId = Guid.NewGuid();
        await fixture.AddOperationAsync(
            failedId,
            Guid.NewGuid(),
            SoftwareImportState.Committed,
            SoftwareImportCommitKnowledge.Confirmed,
            now.AddMinutes(4),
            committedAtUtc: now.AddMinutes(5),
            errorCode: "software.source_cleanup.failed",
            sourceCleanupState: SoftwareSourceCleanupState.Failed);
        var service = new EfRecentSoftwareImportService(
            fixture.ReadOnlyFactory);

        RecentSoftwareImportSnapshot recent =
            await service.ReadRecentAsync(
                TestContext.Current.CancellationToken);
        string hashBeforeLookup = fixture.DatabaseHash();
        RecentSoftwareImportRow? exact =
            await service.ReadByOperationIdAsync(
                declinedDirectoryId,
                TestContext.Current.CancellationToken);

        RecentSoftwareImportRow directory = recent.Rows.Single(row =>
            row.ImportOperationId == declinedDirectoryId);
        Assert.Equal(
            SoftwareSourceCleanupState.Declined,
            directory.SourceCleanupState);
        Assert.Equal(
            SoftwarePackageSourceKind.Directory,
            directory.SourceKind);
        RecentSoftwareImportRow zipRow = recent.Rows.Single(row =>
            row.ImportOperationId == zipId);
        Assert.Equal(
            SoftwareSourceCleanupState.Kept,
            zipRow.SourceCleanupState);
        Assert.Equal(
            SoftwarePackageSourceKind.ZipArchive,
            zipRow.SourceKind);
        RecentSoftwareImportRow failed = recent.Rows.Single(row =>
            row.ImportOperationId == failedId);
        Assert.Equal(
            SoftwareSourceCleanupState.Failed,
            failed.SourceCleanupState);
        Assert.Null(failed.SourceKind);
        Assert.Equal("software.source_cleanup.failed", failed.ErrorCode);
        Assert.NotNull(exact);
        Assert.Equal(
            SoftwareSourceCleanupState.Declined,
            exact.SourceCleanupState);
        Assert.Equal(
            SoftwarePackageSourceKind.Directory,
            exact.SourceKind);
        Assert.Equal(hashBeforeLookup, fixture.DatabaseHash());
    }

    [Fact]
    public async Task Navigation_validation_requires_the_exact_active_operation_package_asset_chain()
    {
        await using SqliteFixture fixture =
            await SqliteFixture.CreateAsync();
        Guid firstOperationId = Guid.NewGuid();
        Guid firstAssetId = Guid.NewGuid();
        Guid secondOperationId = Guid.NewGuid();
        Guid secondAssetId = Guid.NewGuid();
        Guid unconfirmedOperationId = Guid.NewGuid();
        Guid unconfirmedAssetId = Guid.NewGuid();
        DateTimeOffset now =
            DateTimeOffset.Parse("2026-11-25T12:00:00Z");
        await fixture.AddOperationAsync(
            firstOperationId,
            firstAssetId,
            SoftwareImportState.Committed,
            SoftwareImportCommitKnowledge.Confirmed,
            now);
        await fixture.AddCommittedAssetAsync(
            firstOperationId,
            firstAssetId,
            displayName: "Same registered name",
            actualFilename: "first.zip");
        await fixture.AddOperationAsync(
            secondOperationId,
            secondAssetId,
            SoftwareImportState.Committed,
            SoftwareImportCommitKnowledge.Confirmed,
            now.AddSeconds(1));
        await fixture.AddCommittedAssetAsync(
            secondOperationId,
            secondAssetId,
            displayName: "Same registered name",
            actualFilename: "second.zip");
        await fixture.AddOperationAsync(
            unconfirmedOperationId,
            unconfirmedAssetId,
            SoftwareImportState.Prepared,
            SoftwareImportCommitKnowledge.NotAttempted,
            now.AddSeconds(2));
        await fixture.AddCommittedAssetAsync(
            unconfirmedOperationId,
            unconfirmedAssetId,
            displayName: "Prepared package",
            actualFilename: "prepared.zip");
        var service = new EfRecentSoftwareImportService(
            fixture.ReadOnlyFactory);

        RecentSoftwareImportSnapshot snapshot =
            await service.ReadRecentAsync(
                TestContext.Current.CancellationToken);

        RecentSoftwareImportRow first = snapshot.Rows.Single(row =>
            row.ImportOperationId == firstOperationId);
        RecentSoftwareImportRow second = snapshot.Rows.Single(row =>
            row.ImportOperationId == secondOperationId);
        RecentSoftwareImportRow unconfirmed = snapshot.Rows.Single(row =>
            row.ImportOperationId == unconfirmedOperationId);
        Assert.Equal(firstAssetId, first.NavigableLibraryAssetId);
        Assert.Equal(secondAssetId, second.NavigableLibraryAssetId);
        Assert.Equal(
            "Same registered name",
            first.RegisteredDisplayName);
        Assert.Equal(
            "Same registered name",
            second.RegisteredDisplayName);
        Assert.Null(unconfirmed.NavigableLibraryAssetId);
        string hashBeforeValidation = fixture.DatabaseHash();
        Assert.True(await service.ValidateLibraryNavigationAsync(
            firstOperationId,
            firstAssetId,
            TestContext.Current.CancellationToken));
        Assert.False(await service.ValidateLibraryNavigationAsync(
            firstOperationId,
            secondAssetId,
            TestContext.Current.CancellationToken));
        Assert.False(await service.ValidateLibraryNavigationAsync(
            secondOperationId,
            firstAssetId,
            TestContext.Current.CancellationToken));
        Assert.False(await service.ValidateLibraryNavigationAsync(
            unconfirmedOperationId,
            unconfirmedAssetId,
            TestContext.Current.CancellationToken));
        Assert.Equal(
            hashBeforeValidation,
            fixture.DatabaseHash());

        await fixture.SetAssetLifecycleAsync(
            firstAssetId,
            LibraryLifecycleState.Archived);
        RecentSoftwareImportSnapshot archived =
            await service.ReadRecentAsync(
                TestContext.Current.CancellationToken);

        RecentSoftwareImportRow archivedFirst = archived.Rows.Single(row =>
            row.ImportOperationId == firstOperationId);
        Assert.Equal(
            "Same registered name",
            archivedFirst.RegisteredDisplayName);
        Assert.Null(archivedFirst.NavigableLibraryAssetId);
        Assert.False(await service.ValidateLibraryNavigationAsync(
            firstOperationId,
            firstAssetId,
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Latest_twenty_are_stable_across_reopen_and_do_not_write_database()
    {
        await using SqliteFixture fixture =
            await SqliteFixture.CreateAsync();
        DateTimeOffset baseTime =
            DateTimeOffset.Parse("2026-11-25T00:00:00Z");
        for (int index = 0; index < 21; index++)
        {
            await fixture.AddOperationAsync(
                Guid.Parse($"00000000-0000-0000-0000-{index + 1:D12}"),
                Guid.NewGuid(),
                SoftwareImportState.Prepared,
                SoftwareImportCommitKnowledge.NotAttempted,
                baseTime.AddMinutes(index));
        }
        string hashBefore = fixture.DatabaseHash();
        var firstService = new EfRecentSoftwareImportService(
            fixture.ReadOnlyFactory);
        RecentSoftwareImportSnapshot first =
            await firstService.ReadRecentAsync(
                TestContext.Current.CancellationToken);
        string hashAfter = fixture.DatabaseHash();
        var reopenedService = new EfRecentSoftwareImportService(
            fixture.ReadOnlyFactory);
        RecentSoftwareImportSnapshot reopened =
            await reopenedService.ReadRecentAsync(
                TestContext.Current.CancellationToken);

        Assert.True(first.HasMore);
        Assert.Equal(RecentSoftwareImportConstants.MaximumRows,
            first.Rows.Count);
        Assert.Equal(
            Enumerable.Range(2, 20).Reverse(),
            first.Rows.Select(row =>
                int.Parse(row.StoredImportOperationId[^12..])));
        Assert.Equal(
            first.Rows.Select(row => row.StoredImportOperationId),
            reopened.Rows.Select(row => row.StoredImportOperationId));
        Assert.Equal(hashBefore, hashAfter);
    }

    [Fact]
    public async Task Unknown_enum_text_is_a_row_observation_not_a_page_failure()
    {
        await using SqliteFixture fixture =
            await SqliteFixture.CreateAsync();
        Guid operationId = Guid.NewGuid();
        await fixture.InsertRawOperationAsync(
            operationId,
            Guid.NewGuid(),
            state: "future_state",
            commitKnowledge: "confirmed",
            "2026-11-25 12:00:00+00:00",
            sourceCleanupState: "future_cleanup");
        var service = new EfRecentSoftwareImportService(
            fixture.ReadOnlyFactory);

        RecentSoftwareImportSnapshot snapshot =
            await service.ReadRecentAsync(
                TestContext.Current.CancellationToken);

        RecentSoftwareImportRow row = Assert.Single(snapshot.Rows);
        Assert.Equal(operationId, row.ImportOperationId);
        Assert.Null(row.State);
        Assert.Equal(
            RecentSoftwareImportResultState.Unconfirmed,
            row.ResultState);
        Assert.Contains(
            RecentSoftwareImportConstants.InvalidState,
            row.IssueCodes,
            StringComparer.Ordinal);
        Assert.Null(row.SourceCleanupState);
        Assert.DoesNotContain(
            row.IssueCodes,
            code => code.Contains(
                "source_cleanup",
                StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Numeric_enum_text_is_not_parsed_as_the_same_numbered_state()
    {
        await using SqliteFixture fixture =
            await SqliteFixture.CreateAsync();
        Guid operationId = Guid.NewGuid();
        await fixture.InsertRawOperationAsync(
            operationId,
            Guid.NewGuid(),
            state: "3",
            commitKnowledge: "2",
            "2026-11-25 12:00:00+00:00");
        var service = new EfRecentSoftwareImportService(
            fixture.ReadOnlyFactory);

        RecentSoftwareImportSnapshot snapshot =
            await service.ReadRecentAsync(
                TestContext.Current.CancellationToken);

        RecentSoftwareImportRow row = Assert.Single(snapshot.Rows);
        Assert.Null(row.State);
        Assert.Null(row.CommitKnowledge);
        Assert.Equal(
            RecentSoftwareImportResultState.Unconfirmed,
            row.ResultState);
        Assert.Contains(
            RecentSoftwareImportConstants.InvalidState,
            row.IssueCodes,
            StringComparer.Ordinal);
        Assert.Contains(
            RecentSoftwareImportConstants.InvalidCommitKnowledge,
            row.IssueCodes,
            StringComparer.Ordinal);
    }

    [Fact]
    public async Task Cross_offset_dates_are_normalized_and_invalid_dates_sort_last()
    {
        await using SqliteFixture fixture =
            await SqliteFixture.CreateAsync();
        Guid utcA = Guid.Parse(
            "00000000-0000-0000-0000-000000000002");
        Guid plusOne = Guid.Parse(
            "00000000-0000-0000-0000-000000000003");
        Guid utcB = Guid.Parse(
            "00000000-0000-0000-0000-000000000001");
        Guid invalid = Guid.Parse(
            "00000000-0000-0000-0000-000000000004");
        await fixture.InsertRawOperationAsync(
            utcA,
            Guid.NewGuid(),
            "prepared",
            "notattempted",
            "2026-11-25 12:00:00+00:00");
        await fixture.InsertRawOperationAsync(
            plusOne,
            Guid.NewGuid(),
            "prepared",
            "notattempted",
            "2026-11-25 13:30:00+01:00");
        await fixture.InsertRawOperationAsync(
            utcB,
            Guid.NewGuid(),
            "prepared",
            "notattempted",
            "2026-11-25 12:00:00+00:00");
        await fixture.InsertRawOperationAsync(
            invalid,
            Guid.NewGuid(),
            "prepared",
            "notattempted",
            "zz");

        var service = new EfRecentSoftwareImportService(
            fixture.ReadOnlyFactory);
        RecentSoftwareImportSnapshot snapshot =
            await service.ReadRecentAsync(
                TestContext.Current.CancellationToken);

        Assert.Equal(
            new[] { plusOne, utcB, utcA, invalid },
            snapshot.Rows.Select(row =>
                row.ImportOperationId!.Value));
        RecentSoftwareImportRow invalidRow = snapshot.Rows[^1];
        Assert.Null(invalidRow.CreatedAtUtc);
        Assert.Contains(
            RecentSoftwareImportConstants.InvalidCreatedAt,
            invalidRow.IssueCodes,
            StringComparer.Ordinal);
    }

    [Fact]
    public async Task Page_reader_continues_with_exact_utc_and_raw_id_cursor()
    {
        await using SqliteFixture fixture =
            await SqliteFixture.CreateAsync();
        DateTimeOffset baseTime =
            DateTimeOffset.Parse("2026-11-25T12:00:00Z");
        string[] expectedFirstIds = new string[20];
        for (int index = 19; index >= 1; index--)
        {
            string operationText =
                $"00000000-0000-0000-0000-{index:D12}";
            expectedFirstIds[19 - index] = operationText;
            await fixture.InsertRawOperationAsync(
                operationText,
                Guid.NewGuid(),
                "prepared",
                "notattempted",
                baseTime.AddMinutes(index).ToString(
                    "yyyy-MM-dd HH:mm:ss+00:00",
                    System.Globalization.CultureInfo.InvariantCulture));
        }

        const string upperTie =
            "A0000000-0000-0000-0000-000000000020";
        const string lowerTie =
            "a0000000-0000-0000-0000-000000000020";
        const string invalidId =
            "B0000000-0000-0000-0000-000000000021";
        await fixture.InsertRawOperationAsync(
            upperTie,
            Guid.NewGuid(),
            "prepared",
            "notattempted",
            "2026-11-25 13:00:00+01:00");
        await fixture.InsertRawOperationAsync(
            lowerTie,
            Guid.NewGuid(),
            "prepared",
            "notattempted",
            "2026-11-25 12:00:00+00:00");
        await fixture.InsertRawOperationAsync(
            invalidId,
            Guid.NewGuid(),
            "prepared",
            "notattempted",
            "not-a-time");
        expectedFirstIds[^1] = upperTie;
        var service = new EfRecentSoftwareImportService(
            fixture.ReadOnlyFactory);
        string hashBefore = fixture.DatabaseHash();

        RecentSoftwareImportPage first =
            await service.ReadPageAsync(
                after: null,
                TestContext.Current.CancellationToken);

        Assert.Equal(20, first.Rows.Count);
        Assert.True(first.HasMore);
        Assert.Equal(
            expectedFirstIds,
            first.Rows.Select(row => row.StoredImportOperationId));
        Assert.NotNull(first.NextCursor);
        Assert.Equal(
            baseTime.UtcTicks,
            first.NextCursor!.NormalizedCreatedAtUtcTicks);
        Assert.Equal(
            upperTie,
            first.NextCursor!.StoredImportOperationId);

        RecentSoftwareImportPage second =
            await service.ReadPageAsync(
                first.NextCursor,
                TestContext.Current.CancellationToken);

        Assert.False(second.HasMore);
        Assert.Null(second.NextCursor);
        Assert.Equal(
            new[] { lowerTie, invalidId },
            second.Rows.Select(row => row.StoredImportOperationId));
        Assert.Null(second.Rows[1].CreatedAtUtc);
        Assert.Contains(
            RecentSoftwareImportConstants.InvalidCreatedAt,
            second.Rows[1].IssueCodes,
            StringComparer.Ordinal);

        RecentSoftwareImportSnapshot recent =
            await service.ReadRecentAsync(
                TestContext.Current.CancellationToken);

        Assert.True(recent.HasMore);
        Assert.Equal(
            first.Rows.Select(row => row.StoredImportOperationId),
            recent.Rows.Select(row => row.StoredImportOperationId));
        Assert.Equal(hashBefore, fixture.DatabaseHash());
    }

    [Fact]
    public async Task Page_reader_continues_after_an_invalid_time_cursor()
    {
        await using SqliteFixture fixture =
            await SqliteFixture.CreateAsync();
        string[] expectedIds = Enumerable.Range(1, 22)
            .Select(index =>
                $"C0000000-0000-0000-0000-{index:D12}")
            .ToArray();
        foreach (string operationText in expectedIds)
        {
            await fixture.InsertRawOperationAsync(
                operationText,
                Guid.NewGuid(),
                "prepared",
                "notattempted",
                "not-a-time");
        }

        var service = new EfRecentSoftwareImportService(
            fixture.ReadOnlyFactory);
        RecentSoftwareImportPage first =
            await service.ReadPageAsync(
                after: null,
                TestContext.Current.CancellationToken);
        Assert.Equal(20, first.Rows.Count);
        Assert.True(first.HasMore);
        Assert.NotNull(first.NextCursor);
        Assert.Null(first.NextCursor!.NormalizedCreatedAtUtcTicks);
        Assert.Equal(
            expectedIds[19],
            first.NextCursor!.StoredImportOperationId);

        RecentSoftwareImportPage second =
            await service.ReadPageAsync(
                first.NextCursor,
                TestContext.Current.CancellationToken);

        Assert.False(second.HasMore);
        Assert.Null(second.NextCursor);
        Assert.Equal(
            expectedIds[20..],
            second.Rows.Select(row => row.StoredImportOperationId));
        Assert.All(
            second.Rows,
            row => Assert.Null(row.CreatedAtUtc));
    }

    [Fact]
    public async Task Exact_lookup_finds_an_operation_older_than_the_recent_twenty_without_writes()
    {
        await using SqliteFixture fixture =
            await SqliteFixture.CreateAsync();
        DateTimeOffset baseTime =
            DateTimeOffset.Parse("2026-11-25T00:00:00Z");
        Guid oldestOperationId = Guid.Parse(
            "00000000-0000-0000-0000-000000000001");
        for (int index = 0; index < 25; index++)
        {
            await fixture.AddOperationAsync(
                Guid.Parse($"00000000-0000-0000-0000-{index + 1:D12}"),
                Guid.NewGuid(),
                SoftwareImportState.Prepared,
                SoftwareImportCommitKnowledge.NotAttempted,
                baseTime.AddMinutes(index));
        }
        var service = new EfRecentSoftwareImportService(
            fixture.ReadOnlyFactory);
        RecentSoftwareImportSnapshot recent =
            await service.ReadRecentAsync(
                TestContext.Current.CancellationToken);
        Assert.Equal(
            RecentSoftwareImportConstants.MaximumRows,
            recent.Rows.Count);
        Assert.DoesNotContain(
            recent.Rows,
            row => row.ImportOperationId == oldestOperationId);
        string hashBefore =
            fixture.DatabaseHash();

        RecentSoftwareImportRow? older =
            await service.ReadByOperationIdAsync(
                oldestOperationId,
                TestContext.Current.CancellationToken);

        Assert.NotNull(older);
        Assert.Equal(oldestOperationId, older.ImportOperationId);
        Assert.Equal(
            SoftwareImportState.Prepared,
            older.State);
        Assert.Equal(
            hashBefore,
            fixture.DatabaseHash());
    }

    [Fact]
    public async Task Exact_lookup_uses_typed_primary_key_matching_without_a_table_scan()
    {
        await using SqliteFixture fixture =
            await SqliteFixture.CreateAsync();
        Guid operationId = Guid.Parse(
            "ABCDEF01-2345-6789-ABCD-EF0123456789");
        await fixture.AddOperationAsync(
            operationId,
            Guid.NewGuid(),
            SoftwareImportState.Blocked,
            SoftwareImportCommitKnowledge.NotAttempted,
            DateTimeOffset.Parse("2026-11-25T12:00:00Z"),
            errorCode: "software.import.failed");
        var service = new EfRecentSoftwareImportService(
            fixture.ReadOnlyFactory);

        (string storageClass, string storedText) =
            await fixture.ReadStoredOperationIdentityAsync(operationId);
        string[] queryPlan = await fixture.ExplainLookupAsync(operationId);
        _output.WriteLine(
            "EXPLAIN QUERY PLAN: " + string.Join(" | ", queryPlan));
        RecentSoftwareImportRow? upperCaseInput =
            await service.ReadByOperationIdAsync(
                Guid.Parse(operationId.ToString("D").ToUpperInvariant()),
                TestContext.Current.CancellationToken);
        RecentSoftwareImportRow? lowerCaseInput =
            await service.ReadByOperationIdAsync(
                Guid.Parse(operationId.ToString("D").ToLowerInvariant()),
                TestContext.Current.CancellationToken);

        Assert.Equal("text", storageClass, ignoreCase: true);
        Assert.Equal(operationId, Guid.Parse(storedText));
        Assert.Equal(
            storedText,
            operationId.ToString(
                "D",
                System.Globalization.CultureInfo.InvariantCulture)
                .ToUpperInvariant());
        Assert.Contains(
            queryPlan,
            detail => detail.Contains(
                "SEARCH",
                StringComparison.OrdinalIgnoreCase)
                && detail.Contains(
                    "software_import_operations",
                    StringComparison.OrdinalIgnoreCase)
                && detail.Contains(
                    "import_operation_id=?",
                    StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(
            queryPlan,
            detail => detail.Contains(
                "SCAN software_import_operations",
                StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(upperCaseInput);
        Assert.NotNull(lowerCaseInput);
        Assert.Equal(operationId, upperCaseInput.ImportOperationId);
        Assert.Equal(operationId, lowerCaseInput.ImportOperationId);
    }

    [Fact]
    public async Task Exact_lookup_is_scoped_to_one_database_and_missing_is_null()
    {
        await using SqliteFixture first =
            await SqliteFixture.CreateAsync();
        await using SqliteFixture second =
            await SqliteFixture.CreateAsync();
        Guid operationId = Guid.NewGuid();
        await first.AddOperationAsync(
            operationId,
            Guid.NewGuid(),
            SoftwareImportState.Blocked,
            SoftwareImportCommitKnowledge.NotAttempted,
            DateTimeOffset.Parse("2026-11-25T12:00:00Z"),
            errorCode: "software.import.failed");
        var firstService = new EfRecentSoftwareImportService(
            first.ReadOnlyFactory);
        var secondService = new EfRecentSoftwareImportService(
            second.ReadOnlyFactory);

        RecentSoftwareImportRow? found =
            await firstService.ReadByOperationIdAsync(
                operationId,
                TestContext.Current.CancellationToken);
        RecentSoftwareImportRow? otherDatabase =
            await secondService.ReadByOperationIdAsync(
                operationId,
                TestContext.Current.CancellationToken);

        Assert.NotNull(found);
        Assert.Equal(operationId, found.ImportOperationId);
        Assert.Equal(
            RecentSoftwareImportResultState.Blocked,
            found.ResultState);
        Assert.Equal("software.import.failed", found.ErrorCode);
        Assert.Null(otherDatabase);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => firstService.ReadByOperationIdAsync(
                Guid.Empty,
                TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Exact_lookup_keeps_same_registered_name_rows_distinct_by_operation()
    {
        await using SqliteFixture fixture =
            await SqliteFixture.CreateAsync();
        Guid firstOperationId = Guid.NewGuid();
        Guid firstAssetId = Guid.NewGuid();
        Guid secondOperationId = Guid.NewGuid();
        Guid secondAssetId = Guid.NewGuid();
        DateTimeOffset now =
            DateTimeOffset.Parse("2026-11-25T12:00:00Z");
        await fixture.AddOperationAsync(
            firstOperationId,
            firstAssetId,
            SoftwareImportState.Committed,
            SoftwareImportCommitKnowledge.Confirmed,
            now);
        await fixture.AddCommittedAssetAsync(
            firstOperationId,
            firstAssetId,
            displayName: "Same imported name",
            actualFilename: "first.zip");
        await fixture.AddOperationAsync(
            secondOperationId,
            secondAssetId,
            SoftwareImportState.Committed,
            SoftwareImportCommitKnowledge.Confirmed,
            now.AddMinutes(1));
        await fixture.AddCommittedAssetAsync(
            secondOperationId,
            secondAssetId,
            displayName: "Same imported name",
            actualFilename: "second.zip");
        var service = new EfRecentSoftwareImportService(
            fixture.ReadOnlyFactory);

        RecentSoftwareImportRow? first =
            await service.ReadByOperationIdAsync(
                firstOperationId,
                TestContext.Current.CancellationToken);
        RecentSoftwareImportRow? second =
            await service.ReadByOperationIdAsync(
                secondOperationId,
                TestContext.Current.CancellationToken);

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal(firstOperationId, first.ImportOperationId);
        Assert.Equal(secondOperationId, second.ImportOperationId);
        Assert.Equal(firstAssetId, first.PackageId);
        Assert.Equal(secondAssetId, second.PackageId);
        Assert.Equal("Same imported name", first.RegisteredDisplayName);
        Assert.Equal("Same imported name", second.RegisteredDisplayName);
        Assert.Equal(firstAssetId, first.NavigableLibraryAssetId);
        Assert.Equal(secondAssetId, second.NavigableLibraryAssetId);
    }

    [Fact]
    public async Task Exact_lookup_keeps_an_invalid_enum_as_a_row_observation()
    {
        await using SqliteFixture fixture =
            await SqliteFixture.CreateAsync();
        Guid operationId = Guid.NewGuid();
        await fixture.InsertRawOperationAsync(
            operationId,
            Guid.NewGuid(),
            state: "3",
            commitKnowledge: "2",
            "2026-11-25 12:00:00+00:00");
        var service = new EfRecentSoftwareImportService(
            fixture.ReadOnlyFactory);

        RecentSoftwareImportRow? row =
            await service.ReadByOperationIdAsync(
                operationId,
                TestContext.Current.CancellationToken);

        Assert.NotNull(row);
        Assert.Equal(operationId, row.ImportOperationId);
        Assert.Null(row.State);
        Assert.Null(row.CommitKnowledge);
        Assert.Equal(
            RecentSoftwareImportResultState.Unconfirmed,
            row.ResultState);
        Assert.Contains(
            RecentSoftwareImportConstants.InvalidState,
            row.IssueCodes,
            StringComparer.Ordinal);
        Assert.Contains(
            RecentSoftwareImportConstants.InvalidCommitKnowledge,
            row.IssueCodes,
            StringComparer.Ordinal);
    }

    private sealed class SqliteFixture : IAsyncDisposable
    {
        private readonly string _root;
        private readonly string _databasePath;

        private SqliteFixture(
            string root,
            string databasePath,
            DbContextOptions<MediaDesktopDbContext> writeOptions,
            DbContextOptions<MediaDesktopDbContext> readOptions)
        {
            _root = root;
            _databasePath = databasePath;
            WritableFactory = new WriteContextFactory(writeOptions);
            ReadOnlyFactory = new ReadOnlyContextFactory(readOptions);
        }

        public IDbContextFactory<MediaDesktopDbContext>
            WritableFactory { get; }

        public IReadOnlyDiagnosticDbContextFactory
            ReadOnlyFactory { get; }

        public static async Task<SqliteFixture> CreateAsync()
        {
            string root = Path.Combine(
                Path.GetTempPath(),
                $"tracefold-recent-software-import-{Guid.NewGuid():N}");
            Directory.CreateDirectory(root);
            string databasePath = Path.Combine(root, "activity.db");
            string writeConnection =
                $"Data Source={databasePath};Pooling=False";
            var writeOptions =
                new DbContextOptionsBuilder<MediaDesktopDbContext>()
                    .UseSqlite(writeConnection)
                    .Options;
            var readOptions =
                new DbContextOptionsBuilder<MediaDesktopDbContext>()
                    .UseSqlite(new SqliteConnectionStringBuilder
                    {
                        DataSource = databasePath,
                        Mode = SqliteOpenMode.ReadOnly,
                        Pooling = false
                    }.ToString())
                    .Options;
            var fixture = new SqliteFixture(
                root,
                databasePath,
                writeOptions,
                readOptions);
            await using MediaDesktopDbContext context =
                await fixture.WritableFactory.CreateDbContextAsync();
            await context.Database.MigrateAsync();
            return fixture;
        }

        public async Task AddOperationAsync(
            Guid operationId,
            Guid packageId,
            SoftwareImportState state,
            SoftwareImportCommitKnowledge knowledge,
            DateTimeOffset createdAtUtc,
            DateTimeOffset? committedAtUtc = null,
            string? errorCode = null,
            SoftwareSourceCleanupState sourceCleanupState =
                SoftwareSourceCleanupState.Kept)
        {
            await using MediaDesktopDbContext context =
                await WritableFactory.CreateDbContextAsync();
            context.SoftwareImportOperations.Add(
                new SoftwareImportOperationRow
                {
                    ImportOperationId = operationId,
                    PackageId = packageId,
                    IntentFingerprint = new string('A', 64),
                    IntentJson = "{}",
                    State = state,
                    CommitKnowledge = knowledge,
                    SourceCleanupState = sourceCleanupState,
                    ErrorCode = errorCode,
                    CreatedAtUtc = createdAtUtc,
                    UpdatedAtUtc = createdAtUtc,
                    CommittedAtUtc = committedAtUtc
                });
            await context.SaveChangesAsync();
        }

        public async Task AddCommittedAssetAsync(
            Guid operationId,
            Guid packageId,
            string displayName,
            string actualFilename,
            SoftwarePackageSourceKind sourceKind =
                SoftwarePackageSourceKind.ZipArchive)
        {
            await using MediaDesktopDbContext context =
                await WritableFactory.CreateDbContextAsync();
            DateTimeOffset now =
                DateTimeOffset.Parse("2026-11-25T12:00:00Z");
            MediaAssetRow asset = Asset(
                packageId,
                displayName,
                actualFilename,
                now);
            context.MediaAssets.Add(asset);
            context.SoftwarePackages.Add(new SoftwarePackageRow
            {
                AssetId = packageId,
                ImportOperationId = operationId,
                StageOperationId = Guid.NewGuid(),
                PublicationId = Guid.NewGuid(),
                SourceKind = sourceKind,
                SourceFullPath = sourceKind
                    == SoftwarePackageSourceKind.ZipArchive
                        ? @"C:\fixture\package.zip"
                        : @"C:\fixture\package",
                SourceLength = sourceKind
                    == SoftwarePackageSourceKind.ZipArchive
                        ? 125
                        : null,
                SourceSha256 = sourceKind
                    == SoftwarePackageSourceKind.ZipArchive
                        ? new string('C', 64)
                        : null,
                SourceInventorySha256 = new string('D', 64),
                TotalCompressedBytes = sourceKind
                    == SoftwarePackageSourceKind.ZipArchive
                        ? 125
                        : 0,
                RelativePayloadPath =
                    $"fixture-{packageId:N}",
                NormalizedRelativePath =
                    $"FIXTURE-{packageId:N}",
                PayloadSha256 = new string('E', 64),
                PayloadVersion = 1,
                TotalFileBytes = 125,
                FileCount = 5,
                DirectoryCount = 4,
                ContainerVolumeSerialNumber = "0000000000000001",
                ContainerFileId = "00000000000000000000000000000001",
                TargetPayloadVolumeSerialNumber =
                    "0000000000000001",
                TargetPayloadFileId =
                    "00000000000000000000000000000002",
                PublishedAtUtc = now,
                Asset = asset
            });
            await context.SaveChangesAsync();
        }

        public async Task AddAssetOnlyAsync(
            Guid packageId,
            string displayName,
            string actualFilename)
        {
            await using MediaDesktopDbContext context =
                await WritableFactory.CreateDbContextAsync();
            context.MediaAssets.Add(Asset(
                packageId,
                displayName,
                actualFilename,
                DateTimeOffset.Parse("2026-11-25T12:00:00Z")));
            await context.SaveChangesAsync();
        }

        private static MediaAssetRow Asset(
            Guid packageId,
            string displayName,
            string actualFilename,
            DateTimeOffset now) =>
            new()
            {
                Id = packageId,
                MediaKind = MediaKind.Software,
                ActualFilename = actualFilename,
                RelativePath = actualFilename,
                NormalizedRelativePath =
                    $"SOFTWARE/{actualFilename.ToUpperInvariant()}",
                StorageRoot = LibraryStorageRoot.Software,
                DisplayName = displayName,
                Size = 125,
                Sha256 = new string('B', 64),
                MetadataVersion = 1,
                LifecycleState = LibraryLifecycleState.Active,
                LifecycleVersion = 1,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            };

        public async Task InsertRawOperationAsync(
            Guid operationId,
            Guid packageId,
            string state,
            string commitKnowledge,
            string createdAtUtc,
            string sourceCleanupState = "kept")
        {
            await InsertRawOperationAsync(
                operationId.ToString("D")
                    .ToUpperInvariant(),
                packageId,
                state,
                commitKnowledge,
                createdAtUtc,
                sourceCleanupState);
        }

        public async Task InsertRawOperationAsync(
            string operationIdText,
            Guid packageId,
            string state,
            string commitKnowledge,
            string createdAtUtc,
            string sourceCleanupState = "kept")
        {
            await using MediaDesktopDbContext context =
                await WritableFactory.CreateDbContextAsync();
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO software_import_operations (
                    import_operation_id, package_id, intent_fingerprint,
                    intent_json, state, commit_knowledge,
                    source_cleanup_state, payload_version,
                    created_at_utc, updated_at_utc)
                VALUES (
                    {operationIdText}, {packageId}, {new string('A', 64)},
                    {"{}"}, {state}, {commitKnowledge},
                    {sourceCleanupState}, {1},
                    {createdAtUtc},
                    {createdAtUtc});
                """);
        }

        public async Task<(string StorageClass, string StoredText)>
            ReadStoredOperationIdentityAsync(Guid operationId)
        {
            await using MediaDesktopDbContext context =
                await ReadOnlyFactory.CreateDbContextAsync();
            DbConnection connection =
                context.Database.GetDbConnection();
            await context.Database.OpenConnectionAsync();
            await using DbCommand command = connection.CreateCommand();
            command.CommandText = """
                SELECT
                    typeof(import_operation_id),
                    CAST(import_operation_id AS TEXT)
                FROM software_import_operations
                WHERE import_operation_id = $operationId
                LIMIT 1;
                """;
            DbParameter parameter = command.CreateParameter();
            parameter.ParameterName = "$operationId";
            parameter.Value = operationId;
            command.Parameters.Add(parameter);
            await using DbDataReader reader =
                await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            return (reader.GetString(0), reader.GetString(1));
        }

        public async Task<string[]> ExplainLookupAsync(Guid operationId)
        {
            await using MediaDesktopDbContext context =
                await ReadOnlyFactory.CreateDbContextAsync();
            DbConnection connection =
                context.Database.GetDbConnection();
            await context.Database.OpenConnectionAsync();
            await using DbCommand command = connection.CreateCommand();
            command.CommandText =
                "EXPLAIN QUERY PLAN " +
                EfRecentSoftwareImportService.LookupQuery;
            DbParameter operationParameter = command.CreateParameter();
            operationParameter.ParameterName = "$operationId";
            operationParameter.Value = operationId;
            command.Parameters.Add(operationParameter);
            DbParameter limitParameter = command.CreateParameter();
            limitParameter.ParameterName = "$limit";
            limitParameter.Value =
                RecentSoftwareImportConstants.MaximumLookupRows;
            command.Parameters.Add(limitParameter);
            var details = new List<string>();
            await using DbDataReader reader =
                await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                details.Add(reader.GetString(3));
            }
            return details.ToArray();
        }

        public async Task SetAssetLifecycleAsync(
            Guid assetId,
            LibraryLifecycleState lifecycleState)
        {
            await using MediaDesktopDbContext context =
                await WritableFactory.CreateDbContextAsync();
            MediaAssetRow asset = await context.MediaAssets.SingleAsync(
                item => item.Id == assetId);
            asset.LifecycleState = lifecycleState;
            asset.LifecycleVersion++;
            asset.UpdatedAtUtc = DateTimeOffset.UtcNow;
            await context.SaveChangesAsync();
        }

        public string DatabaseHash()
        {
            SqliteConnection.ClearAllPools();
            return Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(
                    File.ReadAllBytes(_databasePath)));
        }

        public ValueTask DisposeAsync()
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
            return ValueTask.CompletedTask;
        }

        private sealed class WriteContextFactory(
            DbContextOptions<MediaDesktopDbContext> options)
            : IDbContextFactory<MediaDesktopDbContext>
        {
            public MediaDesktopDbContext CreateDbContext() =>
                new(options);

            public Task<MediaDesktopDbContext> CreateDbContextAsync(
                CancellationToken cancellationToken = default) =>
                Task.FromResult(new MediaDesktopDbContext(options));
        }

        private sealed class ReadOnlyContextFactory(
            DbContextOptions<MediaDesktopDbContext> options)
            : IReadOnlyDiagnosticDbContextFactory
        {
            public ValueTask<MediaDesktopDbContext>
                CreateDbContextAsync(
                CancellationToken cancellationToken = default)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return ValueTask.FromResult(
                    new MediaDesktopDbContext(options));
            }
        }
    }
}
