using System.Reflection;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using TraceFold.Media.Application.Activity;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Preview;
using TraceFold.Media.Application.Software;
using TraceFold.Media.Application.Software.Import;
using TraceFold.Media.Application.Software.Launch;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Controls;
using TraceFold.Media.Desktop.Composition;
using TraceFold.Media.Desktop.Dialogs;
using TraceFold.Media.Desktop.Lifecycle;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Preferences;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Desktop.Tests.Support;
using TraceFold.Media.Domain.Metadata;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Pages;

public sealed class LibrarySoftwareInspectorPreviewGuardTests
{
    [Fact]
    public async Task Software_details_skip_media_preview_and_remain_editable()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        LibraryAssetDetailsDto details = SoftwareDetails();
        var preview = new RecordingPreviewResolver();
        var metadata = new RecordingMetadataService();
        LibraryInspectorViewModel inspector = CreateInspector(
            metadata,
            preview);

        bool loaded = await inspector.TryLoadAsync(
            details,
            cancellationToken);

        Assert.True(loaded);
        Assert.Equal(0, preview.ResolveCalls);
        Assert.Null(inspector.Preview);
        Assert.Null(inspector.PreviewReadLease);
        Assert.Equal(Visibility.Collapsed, inspector.MediaPreviewVisibility);
        Assert.Equal(Visibility.Visible, inspector.EditableMetadataVisibility);
        Assert.Equal(details.Card.Id, inspector.AssetId);
        Assert.Equal(MediaKind.Software, inspector.MediaKind);
        Assert.Equal(
            new MetadataOwner(
                MetadataOwnerKind.MediaAsset,
                details.Card.Id),
            metadata.LastLoadedOwner);
    }

    [Fact]
    public async Task Software_details_show_registered_manifest_entries_and_launch_entries()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        LibraryAssetDetailsDto details = SoftwareDetails();
        IUiStringProvider strings =
            UiStringTestData.FromResources("zh-Hans");
        var catalog = new FixedSoftwareCatalogReader(
            SoftwareSnapshot(
                details.Card.Id,
                details.Card.MetadataVersion,
                [
                    new(0, "assets", SoftwareEntryKind.Directory, 0, null),
                    new(1, "assets/data.bin", SoftwareEntryKind.File, 12,
                        new string('B', 64)),
                    new(2, "empty", SoftwareEntryKind.Directory, 0, null),
                    new(3, "implied/nested/archive.bin",
                        SoftwareEntryKind.File, 8,
                        new string('C', 64))
                ],
                [new(0, "assets/data.bin", [], "assets")]));
        var preview = new RecordingPreviewResolver();
        LibraryInspectorViewModel inspector = CreateInspector(
            new RecordingMetadataService(),
            preview,
            catalog,
            strings);

        Assert.True(await inspector.TryLoadAsync(
            details,
            cancellationToken));

        Assert.Equal(
            Visibility.Visible,
            inspector.SoftwareCatalogVisibility);
        Assert.Equal(
            ["assets/", "data.bin", "empty/", "implied/",
                "nested/", "archive.bin"],
            inspector.SoftwareInventoryRows.Select(row => row.DisplayName));
        Assert.Equal(
            "文件 2 个 · 目录 4 个 · 当前显示 6/6",
            inspector.SoftwareCatalogCountsText);
        Assert.Equal(
            Visibility.Collapsed,
            inspector.SoftwareCatalogEmptyVisibility);
        Assert.Equal(
            Visibility.Collapsed,
            inspector.SoftwareLaunchEmptyVisibility);
        Assert.False(inspector.HasMoreSoftwareInventory);
        Assert.True(inspector.HasSoftwareLaunchEntries);
        Assert.Equal(
            "启动项 1 · assets/data.bin",
            Assert.Single(inspector.SoftwareLaunchEntryRows).Label);
        Assert.Contains(
            "目录",
            inspector.SoftwareInventoryRows.Select(row => row.KindText));
        Assert.Contains(
            "文件 · 12 B",
            inspector.SoftwareInventoryRows.Select(row => row.KindText));
        Assert.Equal(0, preview.ResolveCalls);
        Assert.DoesNotContain(
            inspector.SoftwareInventoryRows,
            row => Path.IsPathRooted(row.RelativePath));
    }

    [Fact]
    public async Task Software_launch_history_is_package_scoped_and_shows_only_safe_facts()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        LibraryAssetDetailsDto details = SoftwareDetails();
        Guid newerLaunch = Guid.Parse(
            "10000000-0000-4000-8000-000000000002");
        Guid olderLaunch = Guid.Parse(
            "10000000-0000-4000-8000-000000000001");
        var catalog = new FixedSoftwareCatalogReader(
            SoftwareSnapshot(
                details.Card.Id,
                details.Card.MetadataVersion,
                [
                    new(0, "bin", SoftwareEntryKind.Directory, 0, null),
                    new(
                        1,
                        "bin/app.exe",
                        SoftwareEntryKind.File,
                        3,
                        new string('B', 64))
                ],
                [new(0, "bin/app.exe", ["secret-argument"], "bin")]));
        var history = new FixedSoftwareLaunchHistoryReader(
            details.Card.Id,
            new(
                HasMore: false,
                [
                    new(
                        newerLaunch,
                        LaunchOrdinal: 0,
                        SoftwareLaunchLedgerState.Exited,
                        Revision: 3,
                        new DateTimeOffset(
                            2026,
                            12,
                            6,
                            10,
                            0,
                            0,
                            TimeSpan.Zero),
                        new DateTimeOffset(
                            2026,
                            12,
                            6,
                            10,
                            5,
                            0,
                            TimeSpan.Zero)),
                    new(
                        olderLaunch,
                        LaunchOrdinal: 0,
                        SoftwareLaunchLedgerState.NotStarted,
                        Revision: 1,
                        new DateTimeOffset(
                            2026,
                            12,
                            6,
                            9,
                            0,
                            0,
                            TimeSpan.Zero),
                        new DateTimeOffset(
                            2026,
                            12,
                            6,
                            9,
                            0,
                            1,
                            TimeSpan.Zero))
                ]));
        LibraryInspectorViewModel inspector = CreateInspector(
            new RecordingMetadataService(),
            new RecordingPreviewResolver(),
            catalog,
            UiStringTestData.FromResources("zh-Hans"),
            history);

        Assert.True(await inspector.TryLoadAsync(
            details,
            cancellationToken));

        Assert.Equal(
            [newerLaunch, olderLaunch],
            inspector.SoftwareLaunchHistoryRows.Select(
                row => row.LaunchId));
        Assert.Contains(
            "启动项 1 · 已退出",
            inspector.SoftwareLaunchHistoryRows[0].Label);
        Assert.Contains(
            "启动项 1 · 未启动",
            inspector.SoftwareLaunchHistoryRows[1].Label);
        Assert.All(
            inspector.SoftwareLaunchHistoryRows,
            row =>
            {
                Assert.DoesNotContain(
                    "secret-argument",
                    row.Label + row.UpdatedText + row.LaunchIdText
                        + row.AccessibleName);
                Assert.DoesNotContain(
                    "bin/app.exe",
                    row.Label + row.UpdatedText + row.LaunchIdText
                        + row.AccessibleName);
            });
        Assert.Equal(
            Visibility.Collapsed,
            inspector.SoftwareLaunchHistoryEmptyVisibility);
        Assert.Equal(
            Visibility.Collapsed,
            inspector.SoftwareLaunchHistoryStatusVisibility);
        Assert.Equal(
            Visibility.Collapsed,
            inspector.SoftwareLaunchHistoryTruncatedVisibility);
    }

    [Fact]
    public async Task Legacy_history_reader_does_not_claim_entry_filter_support()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        LibraryAssetDetailsDto details = SoftwareDetails();
        var catalog = new FixedSoftwareCatalogReader(
            SoftwareSnapshot(
                details.Card.Id,
                details.Card.MetadataVersion,
                [],
                [
                    new(0, "bin/app.exe", [], "bin"),
                    new(1, "tool-b/tool.exe", [], "tool-b")
                ]));
        var history = new FixedSoftwareLaunchHistoryReader(
            details.Card.Id,
            new(HasMore: false, []));
        LibraryInspectorViewModel inspector = CreateInspector(
            new RecordingMetadataService(),
            new RecordingPreviewResolver(),
            catalog,
            UiStringTestData.FromResources("zh-Hans"),
            history);

        Assert.True(await inspector.TryLoadAsync(
            details,
            cancellationToken));
        inspector.SelectedSoftwareLaunchEntry =
            inspector.SoftwareLaunchEntryRows.Single(
                row => row.Ordinal == 1);

        Assert.False(
            inspector.FilterSoftwareLaunchHistoryBySelectedEntryCommand
                .CanExecute(null));
        Assert.Equal(
            Visibility.Collapsed,
            inspector.SoftwareLaunchHistoryEntryFilterVisibility);
    }

    [Fact]
    public async Task Software_launch_history_failure_does_not_hide_registered_inventory()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        LibraryAssetDetailsDto details = SoftwareDetails();
        LibraryInspectorViewModel inspector = CreateInspector(
            new RecordingMetadataService(),
            new RecordingPreviewResolver(),
            new FixedSoftwareCatalogReader(
                SoftwareSnapshot(
                    details.Card.Id,
                    details.Card.MetadataVersion,
                    [
                        new(
                            0,
                            "bin/app.exe",
                            SoftwareEntryKind.File,
                            3,
                            new string('B', 64))
                    ],
                    [])),
            UiStringTestData.FromResources("zh-Hans"),
            new ThrowingSoftwareLaunchHistoryReader(
                new InvalidOperationException("history unavailable")));

        Assert.True(await inspector.TryLoadAsync(
            details,
            cancellationToken));

        Assert.Equal(2, inspector.SoftwareInventoryRows.Count);
        Assert.Empty(inspector.SoftwareLaunchHistoryRows);
        Assert.Equal(
            Visibility.Visible,
            inspector.SoftwareLaunchHistoryStatusVisibility);
        Assert.Contains(
            "无法读取",
            inspector.SoftwareLaunchHistoryStatusMessage);
    }

    [Fact]
    public async Task Software_launch_history_distinguishes_empty_from_unavailable()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        LibraryAssetDetailsDto details = SoftwareDetails();
        SoftwareLaunchCatalogSnapshot snapshot = SoftwareSnapshot(
            details.Card.Id,
            details.Card.MetadataVersion,
            [],
            []);
        LibraryInspectorViewModel empty = CreateInspector(
            new RecordingMetadataService(),
            new RecordingPreviewResolver(),
            new FixedSoftwareCatalogReader(snapshot),
            UiStringTestData.FromResources("zh-Hans"),
            new FixedSoftwareLaunchHistoryReader(
                details.Card.Id,
                new(false, [])));

        Assert.True(await empty.TryLoadAsync(
            details,
            cancellationToken));
        Assert.Equal(
            Visibility.Visible,
            empty.SoftwareLaunchHistoryEmptyVisibility);
        Assert.Equal(
            Visibility.Collapsed,
            empty.SoftwareLaunchHistoryStatusVisibility);

        LibraryInspectorViewModel unavailable = CreateInspector(
            new RecordingMetadataService(),
            new RecordingPreviewResolver(),
            new FixedSoftwareCatalogReader(snapshot),
            UiStringTestData.FromResources("zh-Hans"));

        Assert.True(await unavailable.TryLoadAsync(
            details,
            cancellationToken));
        Assert.Equal(
            Visibility.Collapsed,
            unavailable.SoftwareLaunchHistoryEmptyVisibility);
        Assert.Equal(
            Visibility.Visible,
            unavailable.SoftwareLaunchHistoryStatusVisibility);
        Assert.Contains(
            "无法查看",
            unavailable.SoftwareLaunchHistoryStatusMessage);
    }

    [Fact]
    public async Task Software_import_record_uses_the_exact_snapshot_operation_and_safe_facts()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        LibraryAssetDetailsDto details = SoftwareDetails();
        Guid operationId = Guid.Parse(
            "20000000-0000-4000-8000-000000000001");
        SoftwareLaunchCatalogSnapshot snapshot = SoftwareSnapshot(
            details.Card.Id,
            details.Card.MetadataVersion,
            [],
            [],
            operationId);
        RecentSoftwareImportRow row = SoftwareImportRow(
            operationId,
            details.Card.Id,
            SoftwarePackageSourceKind.Directory,
            SoftwareSourceCleanupState.Declined);
        var lookup = new FixedSoftwareImportLookup(
            operationId,
            row);
        LibraryInspectorViewModel inspector = CreateInspector(
            new RecordingMetadataService(),
            new RecordingPreviewResolver(),
            new FixedSoftwareCatalogReader(snapshot),
            UiStringTestData.FromResources("zh-Hans"),
            softwareImportLookup: lookup);

        Assert.True(await inspector.TryLoadAsync(
            details,
            cancellationToken));
        Assert.Equal(
            Visibility.Visible,
            inspector.SoftwareImportRecordVisibility);
        Assert.True(
            inspector.LoadSoftwareImportRecordCommand.CanExecute(null));

        await inspector.LoadSoftwareImportRecordCommand.ExecuteAsync(null);

        Assert.Equal(1, lookup.Calls);
        Assert.Equal(
            Visibility.Visible,
            inspector.SoftwareImportRecordDetailsVisibility);
        Assert.Equal(
            Visibility.Collapsed,
            inspector.SoftwareImportRecordStatusVisibility);
        Assert.Contains(
            operationId.ToString("D"),
            inspector.SoftwareImportRecordOperationText);
        Assert.Contains(
            "已导入并确认",
            inspector.SoftwareImportRecordCommitText);
        Assert.Contains(
            "目录",
            inspector.SoftwareImportRecordSourceText);
        Assert.Contains(
            "已记录保留源文件",
            inspector.SoftwareImportRecordSourceCleanupText);
        Assert.Contains(
            "发起：2026-12-06 10:00:00Z",
            inspector.SoftwareImportRecordCreatedText);
        Assert.Contains(
            "完成：2026-12-06 10:01:00Z",
            inspector.SoftwareImportRecordCommittedText);
        Assert.DoesNotContain(
            @"C:\",
            inspector.SoftwareImportRecordAccessibleName);
        Assert.DoesNotContain(
            "intent",
            inspector.SoftwareImportRecordAccessibleName,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Software_import_record_rejects_a_wrong_package_chain()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        LibraryAssetDetailsDto details = SoftwareDetails();
        Guid operationId = Guid.Parse(
            "20000000-0000-4000-8000-000000000002");
        SoftwareLaunchCatalogSnapshot snapshot = SoftwareSnapshot(
            details.Card.Id,
            details.Card.MetadataVersion,
            [],
            [],
            operationId);
        RecentSoftwareImportRow wrongPackage = SoftwareImportRow(
            operationId,
            Guid.NewGuid(),
            SoftwarePackageSourceKind.ZipArchive,
            SoftwareSourceCleanupState.Kept);
        LibraryInspectorViewModel inspector = CreateInspector(
            new RecordingMetadataService(),
            new RecordingPreviewResolver(),
            new FixedSoftwareCatalogReader(snapshot),
            UiStringTestData.FromResources("zh-Hans"),
            softwareImportLookup: new FixedSoftwareImportLookup(
                operationId,
                wrongPackage));

        Assert.True(await inspector.TryLoadAsync(
            details,
            cancellationToken));
        await inspector.LoadSoftwareImportRecordCommand.ExecuteAsync(null);

        Assert.False(inspector.HasLoadedSoftwareImportRecord);
        Assert.Empty(inspector.SoftwareImportRecordOperationText);
        Assert.Empty(inspector.SoftwareImportRecordSourceText);
        Assert.Equal(
            Visibility.Visible,
            inspector.SoftwareImportRecordStatusVisibility);
        Assert.Contains(
            "不一致",
            inspector.SoftwareImportRecordStatusMessage);
    }

    [Fact]
    public async Task Stale_software_import_record_does_not_publish_after_selection_change()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        LibraryAssetDetailsDto first = SoftwareDetails(
            Guid.Parse("21111111-2222-4333-8444-555555555555"));
        LibraryAssetDetailsDto second = SoftwareDetails(
            Guid.Parse("26666666-7777-4888-8999-AAAAAAAAAAAA"));
        Guid firstOperation = Guid.Parse(
            "20000000-0000-4000-8000-000000000003");
        Guid secondOperation = Guid.Parse(
            "20000000-0000-4000-8000-000000000004");
        var catalog = new MultiSoftwareCatalogReader(
            [
                SoftwareSnapshot(
                    first.Card.Id,
                    first.Card.MetadataVersion,
                    [],
                    [],
                    firstOperation),
                SoftwareSnapshot(
                    second.Card.Id,
                    second.Card.MetadataVersion,
                    [],
                    [],
                    secondOperation)
            ]);
        var lookup = new BlockingSoftwareImportLookup(
            SoftwareImportRow(
                firstOperation,
                first.Card.Id,
                SoftwarePackageSourceKind.Directory,
                SoftwareSourceCleanupState.Declined));
        LibraryInspectorViewModel inspector = CreateInspector(
            new RecordingMetadataService(),
            new RecordingPreviewResolver(),
            catalog,
            UiStringTestData.FromResources("zh-Hans"),
            softwareImportLookup: lookup);

        Assert.True(await inspector.TryLoadAsync(
            first,
            cancellationToken));
        Task loading =
            inspector.LoadSoftwareImportRecordCommand.ExecuteAsync(null);
        await lookup.Started.Task.WaitAsync(cancellationToken);
        Assert.True(await inspector.TryLoadAsync(
            second,
            cancellationToken));
        lookup.Release.TrySetResult();
        await loading.WaitAsync(cancellationToken);

        Assert.False(inspector.HasLoadedSoftwareImportRecord);
        Assert.Empty(inspector.SoftwareImportRecordOperationText);
        Assert.Empty(inspector.SoftwareImportRecordSourceText);
        Assert.Equal(
            Visibility.Visible,
            inspector.SoftwareImportRecordVisibility);
        Assert.False(inspector.IsSoftwareImportRecordLoading);
    }

    [Fact]
    public async Task Cancelled_software_import_record_read_can_be_retried_on_the_same_asset()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        LibraryAssetDetailsDto details = SoftwareDetails();
        Guid operationId = Guid.Parse(
            "20000000-0000-4000-8000-000000000006");
        var lookup = new CancelThenSucceedSoftwareImportLookup(
            SoftwareImportRow(
                operationId,
                details.Card.Id,
                SoftwarePackageSourceKind.Directory,
                SoftwareSourceCleanupState.Declined));
        LibraryInspectorViewModel inspector = CreateInspector(
            new RecordingMetadataService(),
            new RecordingPreviewResolver(),
            new FixedSoftwareCatalogReader(
                SoftwareSnapshot(
                    details.Card.Id,
                    details.Card.MetadataVersion,
                    [],
                    [],
                    operationId)),
            UiStringTestData.FromResources("zh-Hans"),
            softwareImportLookup: lookup);

        Assert.True(await inspector.TryLoadAsync(
            details,
            cancellationToken));
        Task first =
            inspector.LoadSoftwareImportRecordCommand.ExecuteAsync(null);
        await lookup.FirstStarted.Task.WaitAsync(cancellationToken);
        inspector.LoadSoftwareImportRecordCommand.Cancel();
        await first.WaitAsync(cancellationToken);

        Assert.False(inspector.IsSoftwareImportRecordLoading);
        Assert.False(inspector.HasLoadedSoftwareImportRecord);
        Assert.Contains(
            "可以重试",
            inspector.SoftwareImportRecordStatusMessage);
        Assert.True(
            inspector.LoadSoftwareImportRecordCommand.CanExecute(null));

        await inspector.LoadSoftwareImportRecordCommand.ExecuteAsync(null);

        Assert.Equal(2, lookup.Calls);
        Assert.True(inspector.HasLoadedSoftwareImportRecord);
        Assert.Equal(
            Visibility.Visible,
            inspector.SoftwareImportRecordDetailsVisibility);
        Assert.Equal(
            Visibility.Collapsed,
            inspector.SoftwareImportRecordStatusVisibility);
    }

    [Fact]
    public async Task Software_import_record_distinguishes_unavailable_not_found_and_failure()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        LibraryAssetDetailsDto details = SoftwareDetails();
        Guid operationId = Guid.Parse(
            "20000000-0000-4000-8000-000000000005");
        SoftwareLaunchCatalogSnapshot snapshot = SoftwareSnapshot(
            details.Card.Id,
            details.Card.MetadataVersion,
            [],
            [],
            operationId);

        LibraryInspectorViewModel unavailable = CreateInspector(
            new RecordingMetadataService(),
            new RecordingPreviewResolver(),
            new FixedSoftwareCatalogReader(snapshot),
            UiStringTestData.FromResources("zh-Hans"));
        Assert.True(await unavailable.TryLoadAsync(
            details,
            cancellationToken));
        await unavailable.LoadSoftwareImportRecordCommand.ExecuteAsync(null);
        Assert.Contains(
            "无法查看",
            unavailable.SoftwareImportRecordStatusMessage);

        LibraryInspectorViewModel notFound = CreateInspector(
            new RecordingMetadataService(),
            new RecordingPreviewResolver(),
            new FixedSoftwareCatalogReader(snapshot),
            UiStringTestData.FromResources("zh-Hans"),
            softwareImportLookup: new FixedSoftwareImportLookup(
                operationId,
                null));
        Assert.True(await notFound.TryLoadAsync(
            details,
            cancellationToken));
        await notFound.LoadSoftwareImportRecordCommand.ExecuteAsync(null);
        Assert.Contains(
            "没有可读取",
            notFound.SoftwareImportRecordStatusMessage);

        LibraryInspectorViewModel failed = CreateInspector(
            new RecordingMetadataService(),
            new RecordingPreviewResolver(),
            new FixedSoftwareCatalogReader(snapshot),
            UiStringTestData.FromResources("zh-Hans"),
            softwareImportLookup: new ThrowingSoftwareImportLookup(
                new InvalidOperationException("lookup failed")));
        Assert.True(await failed.TryLoadAsync(
            details,
            cancellationToken));
        await failed.LoadSoftwareImportRecordCommand.ExecuteAsync(null);
        Assert.Contains(
            "无法读取",
            failed.SoftwareImportRecordStatusMessage);
    }

    [Fact]
    public async Task Stale_software_launch_history_does_not_publish_after_selection_change()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        LibraryAssetDetailsDto first = SoftwareDetails(
            Guid.Parse("11111111-2222-4333-8444-555555555555"));
        LibraryAssetDetailsDto second = SoftwareDetails(
            Guid.Parse("66666666-7777-4888-8999-AAAAAAAAAAAA"));
        var history = new BlockingSoftwareLaunchHistoryReader(
            new SoftwareLaunchHistoryObservation(
                HasMore: false,
                [
                    new(
                        Guid.NewGuid(),
                        LaunchOrdinal: 0,
                        SoftwareLaunchLedgerState.Exited,
                        Revision: 2,
                        new DateTimeOffset(
                            2026,
                            12,
                            6,
                            10,
                            0,
                            0,
                            TimeSpan.Zero),
                        new DateTimeOffset(
                            2026,
                            12,
                            6,
                            10,
                            1,
                            0,
                            TimeSpan.Zero))
                ]));
        LibraryInspectorViewModel inspector = CreateInspector(
            new RecordingMetadataService(),
            new RecordingPreviewResolver(),
            new FixedSoftwareCatalogReader(
                SoftwareSnapshot(
                    first.Card.Id,
                    first.Card.MetadataVersion,
                    [
                        new(
                            0,
                            "bin/app.exe",
                            SoftwareEntryKind.File,
                            3,
                            new string('B', 64))
                    ],
                    [])),
            UiStringTestData.FromResources("zh-Hans"),
            history);

        Task<bool> loading = inspector.TryLoadAsync(
            first,
            cancellationToken);
        await history.Started.Task.WaitAsync(cancellationToken);
        inspector.SetCurrentSelectionAssetId(second.Card.Id);
        history.Release.TrySetResult();

        Assert.False(await loading.WaitAsync(cancellationToken));
        Assert.Empty(inspector.SoftwareLaunchHistoryRows);
    }

    [Fact]
    public async Task Stale_older_history_page_does_not_replace_new_package_history()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        Guid firstId = Guid.Parse(
            "11111111-2222-4333-8444-555555555555");
        Guid secondId = Guid.Parse(
            "66666666-7777-4888-8999-AAAAAAAAAAAA");
        LibraryAssetDetailsDto first = SoftwareDetails(firstId);
        LibraryAssetDetailsDto second = SoftwareDetails(secondId);
        SoftwareLaunchCatalogSnapshot firstSnapshot = SoftwareSnapshot(
            firstId,
            first.Card.MetadataVersion,
            [],
            []);
        SoftwareLaunchCatalogSnapshot secondSnapshot = SoftwareSnapshot(
            secondId,
            second.Card.MetadataVersion,
            [],
            []);
        var history = new BlockingOlderSoftwareLaunchHistoryReader(
            firstId,
            secondId);
        LibraryInspectorViewModel inspector = CreateInspector(
            new RecordingMetadataService(),
            new RecordingPreviewResolver(),
            new MultiSoftwareCatalogReader(
                [firstSnapshot, secondSnapshot]),
            UiStringTestData.FromResources("zh-Hans"),
            history);

        Assert.True(await inspector.TryLoadAsync(
            first,
            cancellationToken));
        Assert.Equal(
            [history.FirstId],
            inspector.SoftwareLaunchHistoryRows.Select(row => row.LaunchId));
        Task loadMore = inspector.LoadMoreSoftwareLaunchHistoryCommand
            .ExecuteAsync(null);
        await history.OlderStarted.Task.WaitAsync(cancellationToken);

        Assert.True(await inspector.TryLoadAsync(
            second,
            cancellationToken));
        history.ReleaseOlder.TrySetResult();
        await loadMore.WaitAsync(cancellationToken);

        Assert.Equal(
            [history.SecondId],
            inspector.SoftwareLaunchHistoryRows.Select(row => row.LaunchId));
        Assert.False(inspector.HasMoreSoftwareLaunchHistory);
    }

    [Fact]
    public async Task Failed_older_history_page_retains_rows_and_can_retry()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        LibraryAssetDetailsDto details = SoftwareDetails();
        SoftwareLaunchCatalogSnapshot snapshot = SoftwareSnapshot(
            details.Card.Id,
            details.Card.MetadataVersion,
            [],
            []);
        var history = new FlakyOlderSoftwareLaunchHistoryReader(
            details.Card.Id);
        LibraryInspectorViewModel inspector = CreateInspector(
            new RecordingMetadataService(),
            new RecordingPreviewResolver(),
            new FixedSoftwareCatalogReader(snapshot),
            UiStringTestData.FromResources("zh-Hans"),
            history);

        Assert.True(await inspector.TryLoadAsync(
            details,
            cancellationToken));
        int firstPageCount = inspector.SoftwareLaunchHistoryRows.Count;
        Assert.Equal(20, firstPageCount);
        Assert.True(inspector.HasMoreSoftwareLaunchHistory);

        await inspector.LoadMoreSoftwareLaunchHistoryCommand.ExecuteAsync(
            null);
        Assert.Equal(
            firstPageCount,
            inspector.SoftwareLaunchHistoryRows.Count);
        Assert.True(inspector.HasMoreSoftwareLaunchHistory);
        Assert.Equal(
            Visibility.Visible,
            inspector.SoftwareLaunchHistoryStatusVisibility);
        Assert.Equal(
            Visibility.Visible,
            inspector.SoftwareLaunchHistoryLoadMoreVisibility);

        await inspector.LoadMoreSoftwareLaunchHistoryCommand.ExecuteAsync(
            null);
        Assert.Equal(
            firstPageCount + history.OlderCount,
            inspector.SoftwareLaunchHistoryRows.Count);
        Assert.False(inspector.HasMoreSoftwareLaunchHistory);
        Assert.Equal(2, history.LoadMoreCalls);
    }

    [Fact]
    public async Task Software_launch_history_filters_exact_ordinal_and_retries_pages()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        LibraryAssetDetailsDto details = SoftwareDetails();
        SoftwareLaunchCatalogSnapshot snapshot = SoftwareSnapshot(
            details.Card.Id,
            details.Card.MetadataVersion,
            [],
            [
                new(0, "bin/app.exe", [], "bin"),
                new(1, "tool-a/tool.exe", [], "tool-a"),
                new(2, "tool-b/tool.exe", [], "tool-b")
            ]);
        var history = new OrdinalSoftwareLaunchHistoryReader(
            details.Card.Id);
        LibraryInspectorViewModel inspector = CreateInspector(
            new RecordingMetadataService(),
            new RecordingPreviewResolver(),
            new FixedSoftwareCatalogReader(snapshot),
            UiStringTestData.FromResources("zh-Hans"),
            history);

        Assert.True(await inspector.TryLoadAsync(
            details,
            cancellationToken));
        SoftwareLaunchEntryRowViewModel selected =
            inspector.SoftwareLaunchEntryRows.Single(
                row => row.Ordinal == 1);
        inspector.SelectedSoftwareLaunchEntry = selected;
        Assert.True(
            inspector.FilterSoftwareLaunchHistoryBySelectedEntryCommand
                .CanExecute(null));

        await inspector
            .FilterSoftwareLaunchHistoryBySelectedEntryCommand
            .ExecuteAsync(null);

        Assert.Equal(20, inspector.SoftwareLaunchHistoryRows.Count);
        Assert.All(
            inspector.SoftwareLaunchHistoryRows,
            row => Assert.Equal(1, row.Ordinal));
        Assert.True(inspector.HasMoreSoftwareLaunchHistory);
        Assert.Contains("启动项 2", inspector.SoftwareLaunchHistoryFilterText);
        Assert.Equal([1], history.OrdinalRequests);

        history.FailNextOrdinalPage = true;
        await inspector.LoadMoreSoftwareLaunchHistoryCommand.ExecuteAsync(
            null);

        Assert.Equal(20, inspector.SoftwareLaunchHistoryRows.Count);
        Assert.True(inspector.HasMoreSoftwareLaunchHistory);
        Assert.Equal(
            Visibility.Visible,
            inspector.SoftwareLaunchHistoryStatusVisibility);
        Assert.Equal(
            Visibility.Visible,
            inspector.SoftwareLaunchHistoryLoadMoreVisibility);
        Assert.Equal(2, history.OrdinalRequests.Count);
        Assert.All(history.OrdinalRequests, ordinal => Assert.Equal(1, ordinal));

        await inspector.LoadMoreSoftwareLaunchHistoryCommand.ExecuteAsync(
            null);

        Assert.Equal(25, inspector.SoftwareLaunchHistoryRows.Count);
        Assert.All(
            inspector.SoftwareLaunchHistoryRows,
            row => Assert.Equal(1, row.Ordinal));
        Assert.False(inspector.HasMoreSoftwareLaunchHistory);
    }

    [Fact]
    public async Task Late_filtered_refresh_does_not_replace_an_aba_entry_selection()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        LibraryAssetDetailsDto details = SoftwareDetails();
        SoftwareLaunchCatalogSnapshot snapshot = SoftwareSnapshot(
            details.Card.Id,
            details.Card.MetadataVersion,
            [],
            [
                new(0, "bin/app.exe", [], "bin"),
                new(1, "tool-a/tool.exe", [], "tool-a"),
                new(2, "tool-b/tool.exe", [], "tool-b")
            ]);
        var history = new OrdinalSoftwareLaunchHistoryReader(
            details.Card.Id);
        LibraryInspectorViewModel inspector = CreateInspector(
            new RecordingMetadataService(),
            new RecordingPreviewResolver(),
            new FixedSoftwareCatalogReader(snapshot),
            UiStringTestData.FromResources("zh-Hans"),
            history);
        Assert.True(await inspector.TryLoadAsync(
            details,
            cancellationToken));

        SoftwareLaunchEntryRowViewModel first =
            inspector.SoftwareLaunchEntryRows.Single(
                row => row.Ordinal == 1);
        inspector.SelectedSoftwareLaunchEntry = first;
        await inspector
            .FilterSoftwareLaunchHistoryBySelectedEntryCommand
            .ExecuteAsync(null);

        history.HoldOrdinal = 1;
        Task refresh = inspector.RefreshSoftwareLaunchHistoryCommand
            .ExecuteAsync(null);
        await history.OrdinalStarted.Task.WaitAsync(cancellationToken);

        SoftwareLaunchEntryRowViewModel second =
            inspector.SoftwareLaunchEntryRows.Single(
                row => row.Ordinal == 2);
        inspector.SelectedSoftwareLaunchEntry = second;
        await inspector
            .FilterSoftwareLaunchHistoryBySelectedEntryCommand
            .ExecuteAsync(null);
        Assert.All(
            inspector.SoftwareLaunchHistoryRows,
            row => Assert.Equal(2, row.Ordinal));

        history.OrdinalRelease.TrySetResult();
        await refresh.WaitAsync(cancellationToken);

        Assert.Same(second, inspector.SelectedSoftwareLaunchEntry);
        Assert.Equal([1, 1, 2], history.OrdinalRequests);
        Assert.All(
            inspector.SoftwareLaunchHistoryRows,
            row => Assert.Equal(2, row.Ordinal));
        Assert.Contains("启动项 3", inspector.SoftwareLaunchHistoryFilterText);
    }

    [Fact]
    public async Task Entry_scope_change_clears_old_rows_while_blocked_or_failed()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        LibraryAssetDetailsDto details = SoftwareDetails();
        SoftwareLaunchCatalogSnapshot snapshot = SoftwareSnapshot(
            details.Card.Id,
            details.Card.MetadataVersion,
            [],
            [
                new(0, "bin/app.exe", [], "bin"),
                new(1, "tool-a/tool.exe", [], "tool-a"),
                new(2, "tool-b/tool.exe", [], "tool-b")
            ]);
        var history = new OrdinalSoftwareLaunchHistoryReader(
            details.Card.Id);
        LibraryInspectorViewModel inspector = CreateInspector(
            new RecordingMetadataService(),
            new RecordingPreviewResolver(),
            new FixedSoftwareCatalogReader(snapshot),
            UiStringTestData.FromResources("zh-Hans"),
            history);
        Assert.True(await inspector.TryLoadAsync(
            details,
            cancellationToken));
        int wholePackageRows = inspector.SoftwareLaunchHistoryRows.Count;
        Assert.Equal(20, wholePackageRows);

        SoftwareLaunchEntryRowViewModel first =
            inspector.SoftwareLaunchEntryRows.Single(
                row => row.Ordinal == 1);
        history.HoldOrdinal = 1;
        inspector.SelectedSoftwareLaunchEntry = first;
        Task blocked = inspector
            .FilterSoftwareLaunchHistoryBySelectedEntryCommand
            .ExecuteAsync(null);
        await history.OrdinalStarted.Task.WaitAsync(cancellationToken);

        Assert.Empty(inspector.SoftwareLaunchHistoryRows);
        Assert.False(inspector.HasLoadedSoftwareLaunchHistory);
        Assert.False(inspector.HasMoreSoftwareLaunchHistory);
        Assert.True(inspector.IsSoftwareLaunchHistoryLoading);
        Assert.Contains("启动项 2", inspector.SoftwareLaunchHistoryFilterText);

        history.OrdinalRelease.TrySetResult();
        await blocked.WaitAsync(cancellationToken);
        Assert.Equal(20, inspector.SoftwareLaunchHistoryRows.Count);
        Assert.All(
            inspector.SoftwareLaunchHistoryRows,
            row => Assert.Equal(1, row.Ordinal));

        SoftwareLaunchEntryRowViewModel second =
            inspector.SoftwareLaunchEntryRows.Single(
                row => row.Ordinal == 2);
        inspector.SelectedSoftwareLaunchEntry = second;
        history.FailNextOrdinalFirstPage = true;
        await inspector
            .FilterSoftwareLaunchHistoryBySelectedEntryCommand
            .ExecuteAsync(null);

        Assert.Empty(inspector.SoftwareLaunchHistoryRows);
        Assert.True(inspector.HasLoadedSoftwareLaunchHistory);
        Assert.False(inspector.HasMoreSoftwareLaunchHistory);
        Assert.Equal(
            Visibility.Visible,
            inspector.SoftwareLaunchHistoryStatusVisibility);
        Assert.Contains("启动项 3", inspector.SoftwareLaunchHistoryFilterText);

        await inspector
            .FilterSoftwareLaunchHistoryBySelectedEntryCommand
            .ExecuteAsync(null);
        Assert.Equal(20, inspector.SoftwareLaunchHistoryRows.Count);
        Assert.All(
            inspector.SoftwareLaunchHistoryRows,
            row => Assert.Equal(2, row.Ordinal));

        inspector.SelectedSoftwareLaunchEntry = first;
        history.ReturnWrongOrdinalOnce = true;
        await inspector
            .FilterSoftwareLaunchHistoryBySelectedEntryCommand
            .ExecuteAsync(null);
        Assert.Empty(inspector.SoftwareLaunchHistoryRows);
        Assert.True(inspector.HasLoadedSoftwareLaunchHistory);
        Assert.Contains("启动项 2", inspector.SoftwareLaunchHistoryFilterText);

        await inspector
            .FilterSoftwareLaunchHistoryBySelectedEntryCommand
            .ExecuteAsync(null);
        Assert.Equal(20, inspector.SoftwareLaunchHistoryRows.Count);
        Assert.All(
            inspector.SoftwareLaunchHistoryRows,
            row => Assert.Equal(1, row.Ordinal));

        history.FailNextWholeFirstPage = true;
        await inspector
            .ClearSoftwareLaunchHistoryEntryFilterCommand
            .ExecuteAsync(null);

        Assert.Empty(inspector.SoftwareLaunchHistoryRows);
        Assert.True(inspector.HasLoadedSoftwareLaunchHistory);
        Assert.Contains(
            "整个软件包",
            inspector.SoftwareLaunchHistoryFilterText);

        await inspector
            .ClearSoftwareLaunchHistoryEntryFilterCommand
            .ExecuteAsync(null);
        Assert.Equal(20, inspector.SoftwareLaunchHistoryRows.Count);
    }

    [Fact]
    public async Task
        Software_launch_history_status_filter_preserves_dimensions_and_guards_stale_pages()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        LibraryAssetDetailsDto details = SoftwareDetails();
        SoftwareLaunchCatalogSnapshot snapshot = SoftwareSnapshot(
            details.Card.Id,
            details.Card.MetadataVersion,
            [],
            [
                new(0, "bin/app.exe", [], "bin"),
                new(1, "tool-a/tool.exe", [], "tool-a"),
                new(2, "tool-b/tool.exe", [], "tool-b")
            ]);
        var history = new StatusSoftwareLaunchHistoryReader(
            details.Card.Id);
        LibraryInspectorViewModel inspector = CreateInspector(
            new RecordingMetadataService(),
            new RecordingPreviewResolver(),
            new FixedSoftwareCatalogReader(snapshot),
            UiStringTestData.FromResources("zh-Hans"),
            history);

        Assert.True(await inspector.TryLoadAsync(
            details,
            cancellationToken));
        Assert.Equal(
            [
                null,
                SoftwareLaunchLedgerState.Starting,
                SoftwareLaunchLedgerState.CreatedSuspended,
                SoftwareLaunchLedgerState.Running,
                SoftwareLaunchLedgerState.Unknown,
                SoftwareLaunchLedgerState.Exited,
                SoftwareLaunchLedgerState.NotStarted
            ],
            inspector.SoftwareLaunchHistoryStatusOptions
                .Select(option => option.State));
        Assert.Equal(
            Visibility.Visible,
            inspector.SoftwareLaunchHistoryStatusFilterVisibility);
        Assert.Equal(
            Visibility.Collapsed,
            inspector.SoftwareLaunchHistoryClearStatusFilterVisibility);
        Assert.Equal(20, inspector.SoftwareLaunchHistoryRows.Count);
        Assert.True(inspector.HasMoreSoftwareLaunchHistory);

        int requestCount = history.Requests.Count;
        Guid firstLaunchId =
            inspector.SoftwareLaunchHistoryRows[0].LaunchId;
        SoftwareLaunchHistoryStatusFilterOption notStarted =
            inspector.SoftwareLaunchHistoryStatusOptions.Single(
                option => option.State
                    == SoftwareLaunchLedgerState.NotStarted);
        inspector.SelectedSoftwareLaunchHistoryStatus = notStarted;
        Assert.Equal(requestCount, history.Requests.Count);
        Assert.Equal(
            firstLaunchId,
            inspector.SoftwareLaunchHistoryRows[0].LaunchId);
        Assert.DoesNotContain(
            "账本历史状态为",
            inspector.SoftwareLaunchHistoryFilterText);

        await inspector.ApplySoftwareLaunchHistoryStatusFilterCommand
            .ExecuteAsync(null);
        StatusSoftwareRequest firstStatus =
            history.Requests[^1];
        Assert.Null(firstStatus.LaunchOrdinal);
        Assert.Equal(
            SoftwareLaunchLedgerState.NotStarted,
            firstStatus.State);
        Assert.Null(firstStatus.After);
        Assert.Equal(20, inspector.SoftwareLaunchHistoryRows.Count);
        Assert.All(
            inspector.SoftwareLaunchHistoryRows,
            row => Assert.Contains("未启动", row.Label));
        Assert.True(inspector.HasMoreSoftwareLaunchHistory);
        Assert.Equal(
            Visibility.Visible,
            inspector.SoftwareLaunchHistoryClearStatusFilterVisibility);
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
        StatusSoftwareRequest intersection =
            history.Requests[^1];
        Assert.Equal(1, intersection.LaunchOrdinal);
        Assert.Equal(
            SoftwareLaunchLedgerState.NotStarted,
            intersection.State);
        Assert.Equal(20, inspector.SoftwareLaunchHistoryRows.Count);
        Assert.All(
            inspector.SoftwareLaunchHistoryRows,
            row =>
            {
                Assert.Equal(1, row.Ordinal);
                Assert.Contains("未启动", row.Label);
            });
        Assert.True(inspector.HasMoreSoftwareLaunchHistory);

        SoftwareLaunchEntryRowViewModel pendingEntryTwo =
            inspector.SoftwareLaunchEntryRows.Single(
                row => row.Ordinal == 2);
        Assert.EndsWith(
            "tool.exe",
            pendingEntryTwo.Label,
            StringComparison.Ordinal);
        inspector.SelectedSoftwareLaunchEntry = pendingEntryTwo;
        await inspector.RefreshSoftwareLaunchHistoryCommand
            .ExecuteAsync(null);
        Assert.Equal(1, history.Requests[^1].LaunchOrdinal);
        Assert.Equal(
            SoftwareLaunchLedgerState.NotStarted,
            history.Requests[^1].State);
        Assert.Null(history.Requests[^1].After);
        Assert.All(
            inspector.SoftwareLaunchHistoryRows,
            row =>
            {
                Assert.Equal(1, row.Ordinal);
                Assert.Contains("未启动", row.Label);
            });

        history.FailNextStatusOlderPage = true;
        await inspector.LoadMoreSoftwareLaunchHistoryCommand
            .ExecuteAsync(null);
        Assert.Equal(20, inspector.SoftwareLaunchHistoryRows.Count);
        Assert.True(inspector.HasMoreSoftwareLaunchHistory);
        Assert.Equal(
            Visibility.Visible,
            inspector.SoftwareLaunchHistoryStatusVisibility);
        Assert.NotNull(history.Requests[^1].After);
        Assert.Equal(
            SoftwareLaunchLedgerState.NotStarted,
            history.Requests[^1].State);
        Assert.Equal(1, history.Requests[^1].LaunchOrdinal);

        await inspector.LoadMoreSoftwareLaunchHistoryCommand
            .ExecuteAsync(null);
        Assert.Equal(23, inspector.SoftwareLaunchHistoryRows.Count);
        Assert.False(inspector.HasMoreSoftwareLaunchHistory);
        Assert.Equal(
            Visibility.Collapsed,
            inspector.SoftwareLaunchHistoryStatusVisibility);

        history.HoldNextStatusRequest();
        Task heldRefresh = inspector.RefreshSoftwareLaunchHistoryCommand
            .ExecuteAsync(null);
        await history.WaitForHeldRequest()
            .WaitAsync(cancellationToken);
        inspector.SelectedSoftwareLaunchHistoryStatus =
            inspector.SoftwareLaunchHistoryStatusOptions.Single(
                option => option.State
                    == SoftwareLaunchLedgerState.Running);
        history.ReleaseHeldRequest();
        await heldRefresh.WaitAsync(cancellationToken);
        Assert.Equal(20, inspector.SoftwareLaunchHistoryRows.Count);
        Assert.True(inspector.HasMoreSoftwareLaunchHistory);
        Assert.All(
            inspector.SoftwareLaunchHistoryRows,
            row =>
            {
                Assert.Equal(1, row.Ordinal);
                Assert.Contains("未启动", row.Label);
            });
        Assert.Contains(
            "未启动",
            inspector.SoftwareLaunchHistoryFilterText);

        await inspector.ClearSoftwareLaunchHistoryEntryFilterCommand
            .ExecuteAsync(null);
        Assert.Null(inspector.SelectedSoftwareLaunchEntry);
        Assert.Equal(
            SoftwareLaunchLedgerState.NotStarted,
            history.Requests[^1].State);
        Assert.Null(history.Requests[^1].LaunchOrdinal);
        Assert.Equal(
            SoftwareLaunchLedgerState.Running,
            inspector.SelectedSoftwareLaunchHistoryStatus?.State);
        Assert.Equal(20, inspector.SoftwareLaunchHistoryRows.Count);
        Assert.All(
            inspector.SoftwareLaunchHistoryRows,
            row => Assert.Contains("未启动", row.Label));
        Assert.Contains(
            "整个软件包",
            inspector.SoftwareLaunchHistoryFilterText);

        inspector.SelectedSoftwareLaunchEntry =
            inspector.SoftwareLaunchEntryRows.Single(
                row => row.Ordinal == 1);
        await inspector
            .FilterSoftwareLaunchHistoryBySelectedEntryCommand
            .ExecuteAsync(null);
        Assert.Equal(1, history.Requests[^1].LaunchOrdinal);
        Assert.Equal(
            SoftwareLaunchLedgerState.NotStarted,
            history.Requests[^1].State);
        Assert.All(
            inspector.SoftwareLaunchHistoryRows,
            row => Assert.Contains("未启动", row.Label));

        await inspector.ClearSoftwareLaunchHistoryStatusFilterCommand
            .ExecuteAsync(null);
        Assert.Null(
            inspector.SelectedSoftwareLaunchHistoryStatus?.State);
        Assert.Equal(1, inspector.SelectedSoftwareLaunchEntry?.Ordinal);
        Assert.Null(history.Requests[^1].State);
        Assert.Equal(1, history.Requests[^1].LaunchOrdinal);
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

        history.HoldNextStatusRequest();
        Task staleRefresh = inspector.RefreshSoftwareLaunchHistoryCommand
            .ExecuteAsync(null);
        await history.WaitForHeldRequest()
            .WaitAsync(cancellationToken);
        inspector.SelectedSoftwareLaunchHistoryStatus =
            inspector.SoftwareLaunchHistoryStatusOptions.Single(
                option => option.State
                    == SoftwareLaunchLedgerState.Unknown);
        await inspector.ApplySoftwareLaunchHistoryStatusFilterCommand
            .ExecuteAsync(null);
        SoftwareLaunchHistoryRowViewModel unknownRow =
            Assert.Single(inspector.SoftwareLaunchHistoryRows);
        Assert.Contains("状态未知", unknownRow.Label);
        history.ReleaseHeldRequest();
        await staleRefresh.WaitAsync(cancellationToken);
        Assert.Same(
            unknownRow,
            Assert.Single(inspector.SoftwareLaunchHistoryRows));

        history.ReturnWrongStateOnce = true;
        inspector.SelectedSoftwareLaunchHistoryStatus =
            inspector.SoftwareLaunchHistoryStatusOptions.Single(
                option => option.State
                    == SoftwareLaunchLedgerState.Exited);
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

        inspector.SelectedSoftwareLaunchHistoryStatus = notStarted;
        await inspector.ApplySoftwareLaunchHistoryStatusFilterCommand
            .ExecuteAsync(null);
        Assert.NotEmpty(inspector.SoftwareLaunchHistoryRows);
        await inspector.ResetAsync(cancellationToken);
        Assert.Null(inspector.AssetId);
        Assert.Null(
            inspector.SelectedSoftwareLaunchHistoryStatus?.State);
        Assert.Null(inspector.SelectedSoftwareLaunchEntry);
        Assert.DoesNotContain(
            "账本历史状态为",
            inspector.SoftwareLaunchHistoryFilterText);
        Assert.Empty(inspector.SoftwareLaunchHistoryRows);
    }

    [Fact]
    public async Task
        Status_scope_ABA_rejects_late_success_and_failure_from_the_first_A()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        LibraryAssetDetailsDto details = SoftwareDetails();
        SoftwareLaunchCatalogSnapshot snapshot = SoftwareSnapshot(
            details.Card.Id,
            details.Card.MetadataVersion,
            [],
            [
                new(0, "bin/app.exe", [], "bin"),
                new(1, "tool-a/tool.exe", [], "tool-a")
            ]);
        var history = new StatusSoftwareLaunchHistoryReader(
            details.Card.Id);
        LibraryInspectorViewModel inspector = CreateInspector(
            new RecordingMetadataService(),
            new RecordingPreviewResolver(),
            new FixedSoftwareCatalogReader(snapshot),
            UiStringTestData.FromResources("zh-Hans"),
            history);
        Assert.True(await inspector.TryLoadAsync(
            details,
            cancellationToken));
        SoftwareLaunchHistoryStatusFilterOption notStarted =
            inspector.SoftwareLaunchHistoryStatusOptions.Single(
                option => option.State
                    == SoftwareLaunchLedgerState.NotStarted);
        SoftwareLaunchHistoryStatusFilterOption exited =
            inspector.SoftwareLaunchHistoryStatusOptions.Single(
                option => option.State
                    == SoftwareLaunchLedgerState.Exited);
        inspector.SelectedSoftwareLaunchHistoryStatus = notStarted;
        await inspector.ApplySoftwareLaunchHistoryStatusFilterCommand
            .ExecuteAsync(null);
        SoftwareLaunchHistoryRowViewModel[] firstA =
            inspector.SoftwareLaunchHistoryRows.ToArray();
        Assert.Equal(20, firstA.Length);
        Assert.True(inspector.HasMoreSoftwareLaunchHistory);

        history.HoldNextStatusRequest();
        Task lateSuccess = inspector.RefreshSoftwareLaunchHistoryCommand
            .ExecuteAsync(null);
        await history.WaitForHeldRequest()
            .WaitAsync(cancellationToken);
        Guid newerFirstId = history.AddNewerNotStarted(1);
        inspector.SelectedSoftwareLaunchHistoryStatus = exited;
        await inspector.ApplySoftwareLaunchHistoryStatusFilterCommand
            .ExecuteAsync(null);
        Assert.All(
            inspector.SoftwareLaunchHistoryRows,
            row => Assert.Contains("已退出", row.Label));
        inspector.SelectedSoftwareLaunchHistoryStatus = notStarted;
        await inspector.ApplySoftwareLaunchHistoryStatusFilterCommand
            .ExecuteAsync(null);
        Assert.Equal(
            newerFirstId,
            inspector.SoftwareLaunchHistoryRows[0].LaunchId);
        SoftwareLaunchHistoryRowViewModel[] currentA =
            inspector.SoftwareLaunchHistoryRows.ToArray();
        Assert.Equal(20, currentA.Length);
        Assert.True(inspector.HasMoreSoftwareLaunchHistory);
        Assert.NotEqual(
            firstA[^1].LaunchId,
            currentA[^1].LaunchId);

        history.ReleaseHeldRequest();
        await lateSuccess.WaitAsync(cancellationToken);
        Assert.Equal(20, inspector.SoftwareLaunchHistoryRows.Count);
        Assert.True(inspector.HasMoreSoftwareLaunchHistory);
        Assert.Equal(
            SoftwareLaunchLedgerState.NotStarted,
            inspector.SelectedSoftwareLaunchHistoryStatus?.State);
        Assert.Equal(
            Visibility.Collapsed,
            inspector.SoftwareLaunchHistoryStatusVisibility);
        for (int index = 0; index < currentA.Length; index++)
        {
            Assert.Same(
                currentA[index],
                inspector.SoftwareLaunchHistoryRows[index]);
        }

        await inspector.LoadMoreSoftwareLaunchHistoryCommand
            .ExecuteAsync(null);
        Assert.NotNull(history.Requests[^1].After);
        Assert.Equal(
            currentA[^1].LaunchId,
            history.Requests[^1].After!.LaunchId);
        Assert.NotEqual(
            firstA[^1].LaunchId,
            history.Requests[^1].After!.LaunchId);
        Assert.Equal(25, inspector.SoftwareLaunchHistoryRows.Count);
        Assert.False(inspector.HasMoreSoftwareLaunchHistory);

        history.HoldNextStatusRequest(failOnRelease: true);
        Task lateFailure = inspector.RefreshSoftwareLaunchHistoryCommand
            .ExecuteAsync(null);
        await history.WaitForHeldRequest()
            .WaitAsync(cancellationToken);
        Guid newerFailureFirstId = history.AddNewerNotStarted(2);
        inspector.SelectedSoftwareLaunchHistoryStatus = exited;
        await inspector.ApplySoftwareLaunchHistoryStatusFilterCommand
            .ExecuteAsync(null);
        Assert.All(
            inspector.SoftwareLaunchHistoryRows,
            row => Assert.Contains("已退出", row.Label));
        inspector.SelectedSoftwareLaunchHistoryStatus = notStarted;
        await inspector.ApplySoftwareLaunchHistoryStatusFilterCommand
            .ExecuteAsync(null);
        Assert.Equal(
            newerFailureFirstId,
            inspector.SoftwareLaunchHistoryRows[0].LaunchId);
        SoftwareLaunchHistoryRowViewModel[] latestA =
            inspector.SoftwareLaunchHistoryRows.ToArray();
        Assert.Equal(20, latestA.Length);
        Assert.True(inspector.HasMoreSoftwareLaunchHistory);

        history.ReleaseHeldRequest();
        await lateFailure.WaitAsync(cancellationToken);
        Assert.Equal(20, inspector.SoftwareLaunchHistoryRows.Count);
        Assert.True(inspector.HasMoreSoftwareLaunchHistory);
        Assert.Equal(
            SoftwareLaunchLedgerState.NotStarted,
            inspector.SelectedSoftwareLaunchHistoryStatus?.State);
        Assert.Equal(
            Visibility.Collapsed,
            inspector.SoftwareLaunchHistoryStatusVisibility);
        Assert.Equal(
            string.Empty,
            inspector.SoftwareLaunchHistoryStatusMessage);
        for (int index = 0; index < latestA.Length; index++)
        {
            Assert.Same(
                latestA[index],
                inspector.SoftwareLaunchHistoryRows[index]);
        }

        await inspector.LoadMoreSoftwareLaunchHistoryCommand
            .ExecuteAsync(null);
        Assert.NotNull(history.Requests[^1].After);
        Assert.Equal(
            latestA[^1].LaunchId,
            history.Requests[^1].After!.LaunchId);
        Assert.Equal(26, inspector.SoftwareLaunchHistoryRows.Count);
        Assert.False(inspector.HasMoreSoftwareLaunchHistory);
        Assert.All(
            inspector.SoftwareLaunchHistoryRows,
            row => Assert.Contains("未启动", row.Label));
    }

    [Fact]
    public async Task
        Paged_reader_without_status_capability_does_not_claim_status_filter_support()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        LibraryAssetDetailsDto details = SoftwareDetails();
        SoftwareLaunchCatalogSnapshot snapshot = SoftwareSnapshot(
            details.Card.Id,
            details.Card.MetadataVersion,
            [],
            [new(0, "bin/app.exe", [], "bin")]);
        var history = new FlakyOlderSoftwareLaunchHistoryReader(
            details.Card.Id);
        LibraryInspectorViewModel inspector = CreateInspector(
            new RecordingMetadataService(),
            new RecordingPreviewResolver(),
            new FixedSoftwareCatalogReader(snapshot),
            UiStringTestData.FromResources("zh-Hans"),
            history);

        Assert.True(await inspector.TryLoadAsync(
            details,
            cancellationToken));
        Assert.Equal(20, inspector.SoftwareLaunchHistoryRows.Count);
        Assert.Equal(
            Visibility.Collapsed,
            inspector.SoftwareLaunchHistoryStatusFilterVisibility);
        Assert.False(
            inspector.ApplySoftwareLaunchHistoryStatusFilterCommand
                .CanExecute(null));
        inspector.SelectedSoftwareLaunchHistoryStatus =
            inspector.SoftwareLaunchHistoryStatusOptions.Single(
                option => option.State
                    == SoftwareLaunchLedgerState.Unknown);
        Assert.False(
            inspector.ApplySoftwareLaunchHistoryStatusFilterCommand
                .CanExecute(null));
        Assert.Null(inspector.SoftwareLaunchHistoryStatusOptions
            .Single(option => option.State is null)
            .State);
    }

    [Theory]
    [InlineData("zh-Hans", "状态未知", "未启动", "不查询进程")]
    [InlineData("en-US", "Unknown", "Not started", "never inspects processes")]
    public void
        Status_filter_options_distinguish_history_from_liveness_in_both_languages(
            string language,
            string unknownLabel,
            string notStartedLabel,
            string helpFragment)
    {
        LibraryAssetDetailsDto details = SoftwareDetails();
        var history = new StatusSoftwareLaunchHistoryReader(
            details.Card.Id);
        IUiStringProvider strings =
            UiStringTestData.FromResources(language);
        LibraryInspectorViewModel inspector = CreateInspector(
            new RecordingMetadataService(),
            new RecordingPreviewResolver(),
            new FixedSoftwareCatalogReader(SoftwareSnapshot(
                details.Card.Id,
                details.Card.MetadataVersion,
                [],
                [])),
            strings,
            history);

        Assert.Equal(
            unknownLabel,
            inspector.SoftwareLaunchHistoryStatusOptions.Single(
                option => option.State
                    == SoftwareLaunchLedgerState.Unknown).Label);
        Assert.Equal(
            notStartedLabel,
            inspector.SoftwareLaunchHistoryStatusOptions.Single(
                option => option.State
                    == SoftwareLaunchLedgerState.NotStarted).Label);
        Assert.NotEqual(unknownLabel, notStartedLabel);
        Assert.Contains(
            helpFragment,
            inspector.SoftwareLaunchHistoryStatusHelp);
        Assert.Equal(
            strings.Get(UiTextKey.SoftwareLaunchHistoryStatusLabel),
            inspector.SoftwareLaunchHistoryStatusLabel);
    }

    [Fact]
    public async Task Software_manifest_is_paged_and_stale_selection_publishes_nothing()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        LibraryAssetDetailsDto first = SoftwareDetails(
            Guid.Parse("11111111-2222-4333-8444-555555555555"));
        LibraryAssetDetailsDto second = SoftwareDetails(
            Guid.Parse("66666666-7777-4888-8999-AAAAAAAAAAAA"));
        SoftwareLaunchManifestEntry[] manifest = Enumerable.Range(0, 201)
            .Select(index => new SoftwareLaunchManifestEntry(
                index,
                $"file-{index:D3}.bin",
                SoftwareEntryKind.File,
                index,
                new string('C', 64)))
            .ToArray();
        var catalog = new BlockingSoftwareCatalogReader(
            SoftwareSnapshot(
                first.Card.Id,
                first.Card.MetadataVersion,
                manifest,
                []));
        LibraryInspectorViewModel inspector = CreateInspector(
            new RecordingMetadataService(),
            new RecordingPreviewResolver(),
            catalog,
            UiStringTestData.FromResources("zh-Hans"));

        Task<bool> loading = inspector.TryLoadAsync(
            first,
            cancellationToken);
        await catalog.Started.Task.WaitAsync(cancellationToken);
        inspector.SetCurrentSelectionAssetId(second.Card.Id);
        catalog.Release.TrySetResult();

        Assert.False(await loading.WaitAsync(cancellationToken));
        Assert.Empty(inspector.SoftwareInventoryRows);
        Assert.Empty(inspector.SoftwareLaunchEntryRows);

        var currentCatalog = new FixedSoftwareCatalogReader(
            SoftwareSnapshot(
                second.Card.Id,
                second.Card.MetadataVersion,
                manifest,
                []));
        LibraryInspectorViewModel paged = CreateInspector(
            new RecordingMetadataService(),
            new RecordingPreviewResolver(),
            currentCatalog,
            UiStringTestData.FromResources("zh-Hans"));
        Assert.True(await paged.TryLoadAsync(
            second,
            cancellationToken));
        Assert.Equal(200, paged.SoftwareInventoryRows.Count);
        Assert.True(paged.HasMoreSoftwareInventory);
        Assert.Equal(
            "文件 201 个 · 目录 0 个 · 当前显示 200/201",
            paged.SoftwareCatalogCountsText);
        paged.LoadMoreSoftwareInventoryCommand.Execute(null);
        Assert.Equal(201, paged.SoftwareInventoryRows.Count);
        Assert.False(paged.HasMoreSoftwareInventory);
        Assert.Equal(
            "文件 201 个 · 目录 0 个 · 当前显示 201/201",
            paged.SoftwareCatalogCountsText);
        Assert.False(paged.HasSoftwareLaunchEntries);
        Assert.Equal(
            Visibility.Collapsed,
            paged.SoftwareCatalogEmptyVisibility);
        Assert.Equal(
            Visibility.Visible,
            paged.SoftwareLaunchEmptyVisibility);
    }

    [Fact]
    public async Task Software_inventory_search_uses_complete_snapshot_and_clear_restores_paging()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        LibraryAssetDetailsDto details = SoftwareDetails();
        var manifest = new List<SoftwareLaunchManifestEntry>();
        for (int index = 0; index < 220; index++)
        {
            manifest.Add(new SoftwareLaunchManifestEntry(
                index,
                $"file-{index:D3}.bin",
                SoftwareEntryKind.File,
                index,
                new string('C', 64)));
        }
        manifest.Add(new SoftwareLaunchManifestEntry(
            220,
            "folder-a/same.bin",
            SoftwareEntryKind.File,
            4,
            new string('D', 64)));
        manifest.Add(new SoftwareLaunchManifestEntry(
            221,
            "folder-b/same.bin",
            SoftwareEntryKind.File,
            4,
            new string('E', 64)));
        manifest.Add(new SoftwareLaunchManifestEntry(
            222,
            "percent%_literal.bin",
            SoftwareEntryKind.File,
            4,
            new string('F', 64)));
        var inspector = CreateInspector(
            new RecordingMetadataService(),
            new RecordingPreviewResolver(),
            new FixedSoftwareCatalogReader(
                SoftwareSnapshot(
                    details.Card.Id,
                    details.Card.MetadataVersion,
                    manifest,
                    [])),
            UiStringTestData.FromResources("zh-Hans"));

        Assert.True(await inspector.TryLoadAsync(
            details,
            cancellationToken));
        Assert.Equal(200, inspector.SoftwareInventoryRows.Count);
        Assert.DoesNotContain(
            inspector.SoftwareInventoryRows,
            row => row.RelativePath == "file-219.bin");

        inspector.SoftwareInventorySearchQuery = "file-219.bin";
        Assert.True(inspector.SearchSoftwareInventoryCommand.CanExecute(null));
        inspector.SearchSoftwareInventoryCommand.Execute(null);

        SoftwareInventoryRowViewModel lateHit =
            Assert.Single(inspector.SoftwareInventoryRows);
        Assert.Equal("file-219.bin", lateHit.RelativePath);
        Assert.False(inspector.HasMoreSoftwareInventory);
        Assert.Contains(
            "匹配 1/225 条",
            inspector.SoftwareCatalogCountsText);

        inspector.SoftwareInventorySearchQuery = "same.bin";
        inspector.SearchSoftwareInventoryCommand.Execute(null);
        Assert.Equal(
            ["folder-a/same.bin", "folder-b/same.bin"],
            inspector.SoftwareInventoryRows
                .Select(row => row.RelativePath)
                .OrderBy(path => path, StringComparer.Ordinal));

        inspector.SoftwareInventorySearchQuery = "%_";
        inspector.SearchSoftwareInventoryCommand.Execute(null);
        Assert.Equal(
            "percent%_literal.bin",
            Assert.Single(inspector.SoftwareInventoryRows).RelativePath);

        inspector.ClearSoftwareInventorySearchCommand.Execute(null);
        Assert.Equal(string.Empty, inspector.SoftwareInventorySearchQuery);
        Assert.False(inspector.IsSoftwareInventorySearchActive);
        Assert.Equal(200, inspector.SoftwareInventoryRows.Count);
        Assert.True(inspector.HasMoreSoftwareInventory);
        Assert.Contains(
            "当前显示 200/225",
            inspector.SoftwareCatalogCountsText);
    }

    [Fact]
    public async Task Missing_software_catalog_reader_does_not_claim_empty_inventory()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        LibraryInspectorViewModel inspector = CreateInspector(
            new RecordingMetadataService(),
            new RecordingPreviewResolver(),
            strings: UiStringTestData.FromResources("zh-Hans"));

        Assert.True(await inspector.TryLoadAsync(
            SoftwareDetails(),
            cancellationToken));

        Assert.Equal(
            Visibility.Visible,
            inspector.SoftwareCatalogStatusVisibility);
        Assert.Equal(
            Visibility.Collapsed,
            inspector.SoftwareCatalogEmptyVisibility);
        Assert.Equal(
            Visibility.Collapsed,
            inspector.SoftwareLaunchEmptyVisibility);
    }

    [Fact]
    public async Task Null_or_failed_software_catalog_never_claims_empty_inventory()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        LibraryAssetDetailsDto details = SoftwareDetails();
        ISoftwareLaunchCatalogReader[] readers =
        [
            new NullSoftwareCatalogReader(),
            new ThrowingSoftwareCatalogReader(
                new SoftwareLaunchException(
                    SoftwareLaunchErrorCode.NotFound)),
            new ThrowingSoftwareCatalogReader(
                new InvalidOperationException("fixture failure"))
        ];

        foreach (ISoftwareLaunchCatalogReader reader in readers)
        {
            LibraryInspectorViewModel inspector = CreateInspector(
                new RecordingMetadataService(),
                new RecordingPreviewResolver(),
                reader,
                UiStringTestData.FromResources("zh-Hans"));

            Assert.True(await inspector.TryLoadAsync(
                details,
                cancellationToken));
            Assert.Equal(
                Visibility.Visible,
                inspector.SoftwareCatalogStatusVisibility);
            Assert.Equal(
                Visibility.Collapsed,
                inspector.SoftwareCatalogEmptyVisibility);
            Assert.Equal(
                Visibility.Collapsed,
                inspector.SoftwareLaunchEmptyVisibility);
        }
    }

    [Fact]
    public async Task Loading_and_valid_empty_manifests_have_distinct_empty_states()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        LibraryAssetDetailsDto details = SoftwareDetails();
        var catalog = new BlockingSoftwareCatalogReader(
            SoftwareSnapshot(
                details.Card.Id,
                details.Card.MetadataVersion,
                [],
                []));
        LibraryInspectorViewModel inspector = CreateInspector(
            new RecordingMetadataService(),
            new RecordingPreviewResolver(),
            catalog,
            UiStringTestData.FromResources("zh-Hans"));

        Task<bool> loading = inspector.TryLoadAsync(
            details,
            cancellationToken);
        await catalog.Started.Task.WaitAsync(cancellationToken);
        Assert.Equal(
            Visibility.Collapsed,
            inspector.SoftwareCatalogEmptyVisibility);
        Assert.Equal(
            Visibility.Collapsed,
            inspector.SoftwareLaunchEmptyVisibility);

        catalog.Release.TrySetResult();
        Assert.True(await loading.WaitAsync(cancellationToken));
        Assert.Equal(
            Visibility.Visible,
            inspector.SoftwareCatalogEmptyVisibility);
        Assert.Equal(
            Visibility.Visible,
            inspector.SoftwareLaunchEmptyVisibility);
        Assert.Equal(
            Visibility.Collapsed,
            inspector.SoftwareCatalogStatusVisibility);
    }

    [Fact]
    [Trait("Effects", "OwnedNativeFilesystemSqlite")]
    public async Task Prepared_sqlite_inventory_is_consumed_by_the_real_inspector_without_cross_package_leaks()
    {
        string? databasePath = Environment.GetEnvironmentVariable(
            "TRACEFOLD_S1_INVENTORY_DB");
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            Assert.Skip(
                "TRACEFOLD_S1_INVENTORY_DB is required for this inventory probe.");
        }
        Assert.True(
            Path.IsPathFullyQualified(databasePath),
            "The inventory database path must be absolute.");
        Assert.True(
            File.Exists(databasePath),
            "The prepared inventory database is missing.");
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        Guid directoryPackage;
        Guid zipPackage;
        long directoryMetadataVersion;
        long zipMetadataVersion;
        var preparedConnection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false
            }.ToString());
        await preparedConnection.OpenAsync(cancellationToken);
        try
        {
            SqliteCommand query = preparedConnection.CreateCommand();
            try
            {
                query.CommandText = """
                    SELECT id, display_name, metadata_version
                    FROM media_assets
                    WHERE media_kind = 'software'
                      AND display_name IN (
                          'S1-Launch-History-Directory',
                          'S1-Launch-History-ZIP')
                    """;
                await using SqliteDataReader reader =
                    await query.ExecuteReaderAsync(cancellationToken);
                var observed = new Dictionary<string, (
                    Guid Id,
                    long MetadataVersion)>(StringComparer.Ordinal);
                while (await reader.ReadAsync(cancellationToken))
                {
                    observed.Add(
                        reader.GetString(1),
                        (Guid.Parse(reader.GetString(0)),
                            reader.GetInt64(2)));
                }
                (directoryPackage, directoryMetadataVersion) =
                    observed["S1-Launch-History-Directory"];
                (zipPackage, zipMetadataVersion) =
                    observed["S1-Launch-History-ZIP"];
            }
            finally
            {
                query.Dispose();
            }
        }
        finally
        {
            await preparedConnection.DisposeAsync();
        }
        Guid missingPackage = Guid.Parse(
            "81000000-0000-0000-0000-0000000000FF");
        var readOnlyContext = new ReadOnlyContextFactory(databasePath);
        var catalog = new EfSoftwareLaunchCatalogReader(
            readOnlyContext);
        var importRecords =
            new EfRecentSoftwareImportService(readOnlyContext);
        SoftwareLaunchCatalogSnapshot directorySnapshot =
            Assert.IsType<SoftwareLaunchCatalogSnapshot>(
                await catalog.ReadAsync(
                    directoryPackage,
                    directoryPackage,
                    TestContext.Current.CancellationToken));
        SoftwareLaunchCatalogSnapshot zipSnapshot =
            Assert.IsType<SoftwareLaunchCatalogSnapshot>(
                await catalog.ReadAsync(
                    zipPackage,
                    zipPackage,
                    TestContext.Current.CancellationToken));
        LibraryInspectorViewModel inspector = CreateInspector(
            new RecordingMetadataService(),
            new RecordingPreviewResolver(),
            catalog,
            UiStringTestData.FromResources("zh-Hans"),
            softwareImportLookup: importRecords);

        Assert.True(await inspector.TryLoadAsync(
            SoftwareDetails(
                directoryPackage,
                "Registered Package (Directory)",
                metadataVersion: directoryMetadataVersion),
            cancellationToken));
        Assert.True(inspector.SoftwareInventoryRows.Count >= 5);
        Assert.Contains(
            "当前显示",
            inspector.SoftwareCatalogCountsText);
        Assert.True(inspector.HasSoftwareLaunchEntries);
        Assert.Equal(
            "启动项 1 · tools/info.exe",
            Assert.Single(inspector.SoftwareLaunchEntryRows).Label);
        Assert.Equal(
            Visibility.Collapsed,
            inspector.SoftwareCatalogEmptyVisibility);
        Assert.Equal(
            Visibility.Collapsed,
            inspector.SoftwareLaunchEmptyVisibility);
        await inspector.LoadSoftwareImportRecordCommand.ExecuteAsync(null);
        Assert.Contains(
            directorySnapshot.ImportOperationId.ToString("D"),
            inspector.SoftwareImportRecordOperationText);
        Assert.Contains(
            "目录",
            inspector.SoftwareImportRecordSourceText);
        Assert.Equal(
            Visibility.Visible,
            inspector.SoftwareImportRecordDetailsVisibility);

        Assert.True(await inspector.TryLoadAsync(
            SoftwareDetails(
                zipPackage,
                "Registered Package (ZIP)",
                metadataVersion: zipMetadataVersion),
            cancellationToken));
        Assert.True(inspector.SoftwareInventoryRows.Count >= 5);
        Assert.True(inspector.HasSoftwareLaunchEntries);
        Assert.NotEmpty(inspector.SoftwareLaunchEntryRows);
        Assert.Equal(
            Visibility.Collapsed,
            inspector.SoftwareCatalogEmptyVisibility);
        Assert.Equal(
            Visibility.Collapsed,
            inspector.SoftwareLaunchEmptyVisibility);
        await inspector.LoadSoftwareImportRecordCommand.ExecuteAsync(null);
        Assert.Contains(
            zipSnapshot.ImportOperationId.ToString("D"),
            inspector.SoftwareImportRecordOperationText);
        Assert.Contains(
            "ZIP",
            inspector.SoftwareImportRecordSourceText);
        Assert.Equal(
            Visibility.Visible,
            inspector.SoftwareImportRecordDetailsVisibility);

        Assert.True(await inspector.TryLoadAsync(
            SoftwareDetails(
                missingPackage,
                "Missing Package",
                metadataVersion: 1),
            cancellationToken));
        Assert.Empty(inspector.SoftwareInventoryRows);
        Assert.Empty(inspector.SoftwareLaunchEntryRows);
        Assert.Equal(
            Visibility.Visible,
            inspector.SoftwareCatalogStatusVisibility);
        Assert.Equal(
            Visibility.Collapsed,
            inspector.SoftwareCatalogEmptyVisibility);
        Assert.Equal(
            Visibility.Collapsed,
            inspector.SoftwareLaunchEmptyVisibility);

        Assert.True(await inspector.TryLoadAsync(
            SoftwareDetails(
                directoryPackage,
                "Registered Package (Directory)",
                metadataVersion: directoryMetadataVersion),
            cancellationToken));
        Assert.True(inspector.HasSoftwareLaunchEntries);
        Assert.Equal(
            "启动项 1 · tools/info.exe",
            Assert.Single(inspector.SoftwareLaunchEntryRows).Label);
        Assert.Equal(
            Visibility.Collapsed,
            inspector.SoftwareCatalogStatusVisibility);
    }

    [Fact]
    [Trait("Effects", "OwnedNativeFilesystemSqlite")]
    public async Task Production_legacy_host_injects_the_real_catalog_into_the_library_inspector()
    {
        string? databasePath = Environment.GetEnvironmentVariable(
            "TRACEFOLD_S1_INVENTORY_DB");
        string? namespaceDirectory = Environment.GetEnvironmentVariable(
            "TRACEFOLD_S1_NAMESPACE_DIR");
        string? legacyRoot = Environment.GetEnvironmentVariable(
            "TRACEFOLD_S1_LEGACY_ROOT");
        string? userScope = Environment.GetEnvironmentVariable(
            "TRACEFOLD_S1_USER_SCOPE");
        if (string.IsNullOrWhiteSpace(databasePath)
            || string.IsNullOrWhiteSpace(namespaceDirectory)
            || string.IsNullOrWhiteSpace(legacyRoot)
            || string.IsNullOrWhiteSpace(userScope))
        {
            Assert.Skip(
                "Prepared S1 inventory host variables are required.");
        }
        Assert.True(Path.IsPathFullyQualified(databasePath));
        Assert.True(Path.IsPathFullyQualified(namespaceDirectory));
        Assert.True(Path.IsPathFullyQualified(legacyRoot));
        Assert.True(File.Exists(databasePath));
        Assert.True(Directory.Exists(namespaceDirectory));
        Assert.True(Directory.Exists(legacyRoot));
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        Assert.Equal(identity.User?.Value, userScope);

        Guid directoryPackage = Guid.Parse(
            "81000000-0000-0000-0000-000000000001");
        Guid zipPackage = Guid.Parse(
            "81000000-0000-0000-0000-000000000002");
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        var resolver = new Win32RootIdentityResolver();
        var coordinator = new JsonRootClaimCoordinator(
            new SpaceRegistryLocation(namespaceDirectory, userScope),
            resolver,
            Guid.NewGuid());
        ILegacyWriterSession? session = null;
        try
        {
            session = await coordinator.BeginLegacyStartupAsync(
                legacyRoot,
                cancellationToken);
            var paths = new AppDataPaths(
                legacyRoot,
                databasePath,
                Path.Combine(legacyRoot, "logs"),
                Path.Combine(legacyRoot, "work"));
            var preferences = new UiPreferencesRuntime(
                new SessionUiPreferencesStore(paths));
            using IHost host = DesktopCompositionRoot.BuildHost(
                paths,
                coordinator,
                session,
                preferences,
                uiDispatcher: new ImmediateDispatcher());

            Assert.IsType<EfSoftwareLaunchCatalogReader>(
                host.Services.GetRequiredService<
                    ISoftwareLaunchCatalogReader>());
            LibraryInspectorViewModel inspector =
                host.Services.GetRequiredService<
                    LibraryInspectorViewModel>();
            Assert.Same(
                inspector,
                host.Services.GetRequiredService<
                    LibraryViewModel>().Inspector);

            Assert.True(await inspector.TryLoadAsync(
                SoftwareDetails(
                    directoryPackage,
                    "Registered Package (Directory)",
                    metadataVersion: 1),
                cancellationToken));
            Assert.Equal(5, inspector.SoftwareInventoryRows.Count);
            Assert.True(inspector.HasSoftwareLaunchEntries);
            Assert.Equal(
                "启动项 1 · bin/example.exe",
                Assert.Single(inspector.SoftwareLaunchEntryRows).Label);

            Assert.True(await inspector.TryLoadAsync(
                SoftwareDetails(
                    zipPackage,
                    "Registered Package (ZIP)",
                    metadataVersion: 1),
                cancellationToken));
            Assert.Equal(5, inspector.SoftwareInventoryRows.Count);
            Assert.False(inspector.HasSoftwareLaunchEntries);
            Assert.Empty(inspector.SoftwareLaunchEntryRows);
            Assert.Equal(
                Visibility.Visible,
                inspector.SoftwareLaunchEmptyVisibility);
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
        }
    }

    [Fact]
    [Trait("Effects", "OwnedNativeFilesystemSqlite")]
    public async Task Production_managed_host_injects_catalog_and_searches_complete_snapshot()
    {
        string? statePath = Environment.GetEnvironmentVariable(
            "TRACEFOLD_S1_MANAGED_STATE");
        if (string.IsNullOrWhiteSpace(statePath))
        {
            Assert.Skip(
                "TRACEFOLD_S1_MANAGED_STATE is required for this managed-host probe.");
        }
        Assert.True(Path.IsPathFullyQualified(statePath));
        Assert.True(File.Exists(statePath));

        using JsonDocument stateDocument = JsonDocument.Parse(
            await File.ReadAllTextAsync(
                statePath,
                TestContext.Current.CancellationToken));
        JsonElement state = stateDocument.RootElement;
        Guid managedSpaceId = Guid.Parse(
            state.GetProperty("managedSpaceId").GetString()
            ?? throw new InvalidOperationException(
                "Prepared state has no managed space id."));
        string databasePath = state.GetProperty("databasePath")
            .GetString()
            ?? throw new InvalidOperationException(
                "Prepared state has no database path.");
        string registryPath = state.GetProperty("registryPath")
            .GetString()
            ?? throw new InvalidOperationException(
                "Prepared state has no registry path.");
        string managedRoot = state.GetProperty("managedRoot")
            .GetString()
            ?? throw new InvalidOperationException(
                "Prepared state has no managed root.");
        string namespaceDirectory = Path.GetDirectoryName(registryPath)
            ?? throw new InvalidOperationException(
                "Registry path has no namespace directory.");
        foreach (string preparedPath in new[]
        {
            databasePath,
            registryPath,
            managedRoot,
            namespaceDirectory
        })
        {
            Assert.True(Path.IsPathFullyQualified(preparedPath));
        }
        Assert.True(File.Exists(databasePath));
        Assert.True(File.Exists(registryPath));
        Assert.True(Directory.Exists(managedRoot));

        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        string userScope = identity.User?.Value
            ?? throw new InvalidOperationException(
                "The test Windows identity has no user SID.");
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        var resolver = new Win32RootIdentityResolver();
        var coordinator = new JsonRootClaimCoordinator(
            new SpaceRegistryLocation(namespaceDirectory, userScope),
            resolver,
            Guid.NewGuid());
        DesktopLaunchOptions options =
            DesktopLaunchOptions.Managed(new SpaceId(managedSpaceId));
        SpaceContext resolved = await ManagedSpaceLaunchResolver.ResolveAsync(
            options,
            (spaceId, token) =>
                coordinator.ResolveRegisteredReadyAsync(spaceId, token),
            cancellationToken);
        await using ManagedSpaceLaunchSession session =
            await ManagedSpaceLaunchSession.AcquireResolvedPrimaryAsync(
                options,
                resolved,
                coordinator,
                cancellationToken);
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

        Assert.IsType<EfSoftwareLaunchCatalogReader>(
            host.Services.GetRequiredService<
                ISoftwareLaunchCatalogReader>());
        EfRecentSoftwareImportService recentImports =
            Assert.IsType<EfRecentSoftwareImportService>(
                host.Services.GetRequiredService<
                    IRecentSoftwareImportService>());
        Assert.Same(
            recentImports,
            host.Services.GetRequiredService<
                IRecentSoftwareImportLookupService>());
        Assert.Same(
            recentImports,
            host.Services.GetRequiredService<
                IRecentSoftwareImportPageService>());
        LibraryInspectorViewModel inspector =
            host.Services.GetRequiredService<LibraryInspectorViewModel>();
        Assert.Same(
            inspector,
            host.Services.GetRequiredService<LibraryViewModel>().Inspector);

        Guid directoryPackage;
        string directoryName;
        long directoryMetadataVersion;
        long directoryLifecycleVersion;
        Guid directoryOperationId;
        var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false
            }.ToString());
        await connection.OpenAsync(cancellationToken);
        try
        {
            SqliteCommand query = connection.CreateCommand();
            query.CommandText = """
                SELECT ma.id, ma.display_name, ma.metadata_version,
                       ma.lifecycle_version, sp.import_operation_id
                FROM media_assets AS ma
                JOIN software_packages AS sp ON sp.asset_id = ma.id
                WHERE ma.display_name = 'S1-Launch-History-Directory'
                """;
            await using SqliteDataReader reader =
                await query.ExecuteReaderAsync(cancellationToken);
            Assert.True(await reader.ReadAsync(cancellationToken));
            directoryPackage = Guid.Parse(reader.GetString(0));
            directoryName = reader.GetString(1);
            directoryMetadataVersion = reader.GetInt64(2);
            directoryLifecycleVersion = reader.GetInt64(3);
            directoryOperationId = Guid.Parse(reader.GetString(4));
        }
        finally
        {
            await connection.DisposeAsync();
        }

        LibraryAssetDetailsDto directoryDetails = SoftwareDetails(
            directoryPackage,
            directoryName,
            directoryMetadataVersion) with
        {
            Card = SoftwareDetails(
                directoryPackage,
                directoryName,
                directoryMetadataVersion).Card with
            {
                LifecycleVersion = directoryLifecycleVersion
            }
        };
        Assert.True(await inspector.TryLoadAsync(
            directoryDetails,
            cancellationToken));
        await inspector.LoadSoftwareImportRecordCommand.ExecuteAsync(null);
        Assert.Contains(
            directoryOperationId.ToString("D"),
            inspector.SoftwareImportRecordOperationText);
        Assert.Equal(
            Visibility.Visible,
            inspector.SoftwareImportRecordDetailsVisibility);
        Assert.Equal(9, inspector.SoftwareInventoryRows.Count);
        Assert.False(inspector.HasMoreSoftwareInventory);

        inspector.SoftwareInventorySearchQuery = "page-0";
        Assert.True(
            inspector.SearchSoftwareInventoryCommand.CanExecute(null));
        inspector.SearchSoftwareInventoryCommand.Execute(null);
        Assert.Equal(
            [
                "assets/pages/page-01.txt",
                "assets/pages/page-02.txt"
            ],
            inspector.SoftwareInventoryRows
                .Select(row => row.RelativePath)
                .OrderBy(path => path, StringComparer.Ordinal));
        Assert.False(inspector.HasMoreSoftwareInventory);
        Assert.Contains(
            "匹配 2/9 条",
            inspector.SoftwareCatalogCountsText);

        inspector.ClearSoftwareInventorySearchCommand.Execute(null);
        Assert.Equal(9, inspector.SoftwareInventoryRows.Count);
        Assert.False(inspector.HasMoreSoftwareInventory);
        Assert.Contains(
            "当前显示 9/9",
            inspector.SoftwareCatalogCountsText);
    }

    [Fact]
    public async Task Ebook_extensions_expose_only_their_matching_reader_action()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        LibraryInspectorViewModel inspector = CreateInspector(
            new RecordingMetadataService(),
            new RecordingPreviewResolver());

        Assert.True(await inspector.TryLoadAsync(
            Details(MediaKind.EBook, "book.epub"),
            cancellationToken));
        Assert.Equal(
            Visibility.Collapsed,
            inspector.PdfReaderOpenVisibility);
        Assert.Equal(
            Visibility.Visible,
            inspector.EpubTextReaderOpenVisibility);

        Assert.True(await inspector.TryLoadAsync(
            Details(MediaKind.EBook, "book.pdf"),
            cancellationToken));
        Assert.Equal(
            Visibility.Visible,
            inspector.PdfReaderOpenVisibility);
        Assert.Equal(
            Visibility.Collapsed,
            inspector.EpubTextReaderOpenVisibility);
    }

    [Fact]
    public async Task List_selection_of_software_does_not_enter_media_preview()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        LibraryAssetDetailsDto details = SoftwareDetails();
        ViewModelHarness harness = CreateHarness(details);
        await harness.ViewModel.LoadAsync(cancellationToken);
        LibraryCardViewModel software =
            Assert.Single(harness.ViewModel.Items);

        await harness.ViewModel.SelectAsync(
            software,
            cancellationToken);

        Assert.Equal(details.Card.Id, harness.ViewModel.Inspector.AssetId);
        Assert.Equal(
            Visibility.Collapsed,
            harness.ViewModel.Inspector.MediaPreviewVisibility);
        Assert.Null(harness.ViewModel.Inspector.PreviewReadLease);
        Assert.Equal(0, harness.Preview.ResolveCalls);
    }

    [Fact]
    public async Task Search_target_selection_of_software_does_not_enter_media_preview()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        LibraryAssetDetailsDto details = SoftwareDetails();
        ViewModelHarness harness = CreateHarness(details);

        bool found = await harness.ViewModel.OpenSearchTargetAsync(
            details.Card.Id,
            cancellationToken);

        Assert.True(found);
        Assert.Equal(details.Card.Id, harness.ViewModel.SelectedItem?.Id);
        Assert.Equal(details.Card.Id, harness.ViewModel.Inspector.AssetId);
        Assert.Equal(
            Visibility.Collapsed,
            harness.ViewModel.Inspector.MediaPreviewVisibility);
        Assert.Null(harness.ViewModel.Inspector.PreviewReadLease);
        Assert.Equal(0, harness.Preview.ResolveCalls);
    }

    [Fact]
    public async Task Media_to_software_releases_applied_lease_and_media_reverse_still_resolves()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        LibraryAssetDetailsDto image = Details(MediaKind.Image, "image.png");
        LibraryAssetDetailsDto software =
            SoftwareDetails(Guid.Parse("11111111-2222-4333-8444-555555555555"));
        ViewModelHarness harness = CreateHarness(image, software);
        await harness.ViewModel.LoadAsync(cancellationToken);
        LibraryCardViewModel imageCard =
            harness.ViewModel.Items.Single(item => item.Id == image.Card.Id);
        LibraryCardViewModel softwareCard =
            harness.ViewModel.Items.Single(item => item.Id == software.Card.Id);

        await harness.ViewModel.SelectAsync(imageCard, cancellationToken);
        IPreviewReadLease imageLease =
            Assert.IsAssignableFrom<IPreviewReadLease>(
                harness.ViewModel.Inspector.PreviewReadLease);
        var owner = new MediaPreviewReadLeaseOwner();
        owner.SetApplied(imageLease);

        await harness.ViewModel.SelectAsync(softwareCard, cancellationToken);
        await owner.ReleaseAppliedAsync(
            imageLease,
            () => Task.CompletedTask);

        Assert.Null(owner.Applied);
        Assert.Equal(
            1,
            Assert.IsType<RecordingReadUse>(
                imageLease.ReadUse).DisposeCalls);
        Assert.Null(harness.ViewModel.Inspector.Preview);
        Assert.Null(harness.ViewModel.Inspector.PreviewReadLease);
        Assert.Equal(
            Visibility.Collapsed,
            harness.ViewModel.Inspector.MediaPreviewVisibility);
        Assert.Equal(1, harness.Preview.ResolveCalls);

        await harness.ViewModel.SelectAsync(imageCard, cancellationToken);

        Assert.Equal(2, harness.Preview.ResolveCalls);
        Assert.NotNull(harness.ViewModel.Inspector.Preview);
        Assert.NotNull(harness.ViewModel.Inspector.PreviewReadLease);
        Assert.Equal(
            Visibility.Visible,
            harness.ViewModel.Inspector.MediaPreviewVisibility);
    }

    [Fact]
    public async Task Explicit_entry_review_binds_exact_ordinal_and_never_starts()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        Guid assetId =
            Guid.Parse("71000000-0000-4000-8000-000000000001");
        LibraryAssetDetailsDto details = SoftwareDetails(
            assetId,
            "Same-Entry-Package",
            metadataVersion: 7);
        SoftwareLaunchCatalogSnapshot snapshot = ValidSoftwareLaunchSnapshot(
            assetId,
            metadataVersion: 7,
            lifecycleVersion: 3,
            new(0, "alpha/info.exe", [], "alpha"),
            new(1, "beta/info.exe", [], "beta"));
        var catalog = new FixedSoftwareCatalogReader(snapshot);
        var choices = new RecordingSoftwareLaunchChoiceReader(
            new SoftwareLaunchChoices(
                assetId,
                7,
                3,
                [new(1, "info.exe"), new(0, "info.exe")]));
        var dialog = new RecordingSoftwareLaunchDialogService();
        ViewModelHarness harness = CreateSoftwareLaunchHarness(
            catalog,
            choices,
            dialog,
            details);

        await harness.ViewModel.LoadAsync(cancellationToken);
        LibraryCardViewModel card =
            Assert.Single(harness.ViewModel.Items);
        await harness.ViewModel.SelectAsync(
            card,
            cancellationToken);

        Assert.Equal(
            2,
            harness.ViewModel.Inspector.SoftwareLaunchEntryRows.Count);
        Assert.Equal(
            Visibility.Visible,
            harness.ViewModel.Inspector.SoftwareLaunchReviewVisibility);
        Assert.False(
            harness.ViewModel.ReviewSelectedSoftwareLaunchEntryCommand
                .CanExecute(null));
        SoftwareLaunchEntryRowViewModel row =
            harness.ViewModel.Inspector.SoftwareLaunchEntryRows[1];
        harness.ViewModel.Inspector.SelectedSoftwareLaunchEntry = row;

        Assert.Equal(0, choices.Calls);
        Assert.Equal(0, dialog.ReviewCalls);
        Assert.Equal(0, dialog.ShowCalls);
        Assert.True(
            harness.ViewModel.ReviewSelectedSoftwareLaunchEntryCommand
                .CanExecute(null));

        await harness.ViewModel.ReviewSelectedSoftwareLaunchEntryCommand
            .ExecuteAsync(null)
            .WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);

        Assert.Equal(1, choices.Calls);
        Assert.Equal(
            (assetId, 7L, 3L),
            Assert.Single(choices.Requests));
        Assert.Equal(1, dialog.ReviewCalls);
        Assert.Equal(0, dialog.ShowCalls);
        SoftwareLaunchEntryBinding binding =
            Assert.Single(dialog.ReviewBindings);
        Assert.Equal(
            new SoftwareLaunchTarget(assetId, 7, 3),
            binding.Target);
        Assert.Equal(1, binding.Ordinal);
        Assert.Equal("info.exe", binding.SafeLabel);
        Assert.Equal(
            new SoftwareLaunchPackageDisplay(
                assetId,
                7,
                3,
                "Same-Entry-Package",
                "Same-Entry-Package"),
            Assert.Single(dialog.ReviewPackages));
        Assert.Empty(harness.ViewModel.SoftwareLaunchStartAttempts);
        Assert.Null(harness.ViewModel.LastSoftwareLaunchFailure);
        Assert.Contains(
            "2. info.exe",
            harness.ViewModel.SoftwareLaunchReviewStatusMessage);
        Assert.Equal(
            UiStringTestData.FromResources("zh-Hans").Get(
                UiTextKey.LibrarySoftwareLaunchCancelled),
            harness.ViewModel.SoftwareLaunchStatusMessage);
        Assert.Null(
            harness.ViewModel.Inspector.SelectedSoftwareLaunchEntry);
        Assert.False(
            harness.ViewModel.ReviewSelectedSoftwareLaunchEntryCommand
                .CanExecute(null));
        Assert.True(
            harness.ViewModel.OpenSoftwareLaunchCommand.CanExecute(null));
        await harness.ViewModel.OpenSoftwareLaunchCommand
            .ExecuteAsync(null)
            .WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
        Assert.Equal(1, dialog.ShowCalls);
        Assert.Equal(1, dialog.ReviewCalls);
        Assert.Equal(
            new SoftwareLaunchTarget(assetId, 7, 3),
            Assert.Single(dialog.ShowTargets));
        Assert.Equal(
            new SoftwareLaunchPackageDisplay(
                assetId,
                7,
                3,
                "Same-Entry-Package",
                "Same-Entry-Package"),
            Assert.Single(dialog.ShowPackages));
    }

    [Fact]
    public async Task Entry_review_uses_real_choice_reader_and_recovers_after_stale_catalog()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        Guid assetId =
            Guid.Parse("71000000-0000-4000-8000-000000000002");
        LibraryAssetDetailsDto details = SoftwareDetails(
            assetId,
            "Real-Choice-Package",
            metadataVersion: 7);
        SoftwareLaunchCatalogSnapshot current =
            ValidSoftwareLaunchSnapshot(
                assetId,
                metadataVersion: 7,
                lifecycleVersion: 3,
                new(0, "alpha/info.exe", [], "alpha"),
                new(1, "beta/info.exe", [], "beta"));
        var catalog = new FixedSoftwareCatalogReader(current);
        var choices = new SoftwareLaunchChoiceReader(catalog);
        var dialog = new RecordingSoftwareLaunchDialogService();
        ViewModelHarness harness = CreateSoftwareLaunchHarness(
            catalog,
            choices,
            dialog,
            details);
        IUiStringProvider strings =
            UiStringTestData.FromResources("zh-Hans");

        await harness.ViewModel.LoadAsync(cancellationToken);
        LibraryCardViewModel card =
            Assert.Single(harness.ViewModel.Items);
        await harness.ViewModel.SelectAsync(
            card,
            cancellationToken);
        SoftwareLaunchEntryRowViewModel row =
            harness.ViewModel.Inspector.SoftwareLaunchEntryRows[1];
        harness.ViewModel.Inspector.SelectedSoftwareLaunchEntry = row;
        catalog.Snapshot = ValidSoftwareLaunchSnapshot(
            assetId,
            metadataVersion: 8,
            lifecycleVersion: 3,
            new(0, "alpha/info.exe", [], "alpha"),
            new(1, "beta/info.exe", [], "beta"));

        await harness.ViewModel.ReviewSelectedSoftwareLaunchEntryCommand
            .ExecuteAsync(null)
            .WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);

        Assert.Equal(0, dialog.ReviewCalls);
        Assert.Equal(0, dialog.ShowCalls);
        Assert.Null(
            harness.ViewModel.Inspector.SelectedSoftwareLaunchEntry);
        Assert.Equal(
            strings.Get(UiTextKey.LibrarySoftwareLaunchChanged),
            harness.ViewModel.SoftwareLaunchReviewStatusMessage);
        SoftwareLaunchException stale = Assert.IsType<
            SoftwareLaunchException>(
            harness.ViewModel.LastSoftwareLaunchFailure);
        Assert.Equal(
            SoftwareLaunchErrorCode.StaleMetadata,
            stale.Code);

        catalog.Snapshot = current;
        harness.ViewModel.Inspector.SelectedSoftwareLaunchEntry =
            harness.ViewModel.Inspector.SoftwareLaunchEntryRows[1];
        await harness.ViewModel.ReviewSelectedSoftwareLaunchEntryCommand
            .ExecuteAsync(null)
            .WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);

        Assert.Equal(1, dialog.ReviewCalls);
        SoftwareLaunchEntryBinding binding =
            Assert.Single(dialog.ReviewBindings);
        Assert.Equal(1, binding.Ordinal);
        Assert.Equal("info.exe", binding.SafeLabel);
    }

    [Fact]
    public async Task Entry_review_rejects_bad_choice_projections_without_default_fallback()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        Guid assetId =
            Guid.Parse("71000000-0000-4000-8000-000000000003");
        Guid otherId =
            Guid.Parse("71000000-0000-4000-8000-000000000099");
        IUiStringProvider strings =
            UiStringTestData.FromResources("zh-Hans");
        (SoftwareLaunchChoices Result, string Name)[] cases =
        [
            (new(
                otherId,
                7,
                3,
                [new(0, "info.exe"), new(1, "info.exe")]),
                "wrong-asset"),
            (new(
                assetId,
                8,
                3,
                [new(0, "info.exe"), new(1, "info.exe")]),
                "wrong-metadata"),
            (new(
                assetId,
                7,
                4,
                [new(0, "info.exe"), new(1, "info.exe")]),
                "wrong-lifecycle"),
            (new(assetId, 7, 3, [new(0, "info.exe")]),
                "missing-ordinal"),
            (new(
                assetId,
                7,
                3,
                [new(1, "info.exe"), new(1, "info.exe")]),
                "duplicate-ordinal"),
            (new(assetId, 7, 3, [new(1, " ")]),
                "blank-safe-label")
        ];

        foreach ((SoftwareLaunchChoices result, string name) in cases)
        {
            LibraryAssetDetailsDto details = SoftwareDetails(
                assetId,
                "Bad-Choice-" + name,
                metadataVersion: 7);
            SoftwareLaunchCatalogSnapshot snapshot =
                ValidSoftwareLaunchSnapshot(
                    assetId,
                    metadataVersion: 7,
                    lifecycleVersion: 3,
                    new(0, "alpha/info.exe", [], "alpha"),
                    new(1, "beta/info.exe", [], "beta"));
            var catalog = new FixedSoftwareCatalogReader(snapshot);
            var choices =
                new RecordingSoftwareLaunchChoiceReader(result);
            var dialog = new RecordingSoftwareLaunchDialogService();
            ViewModelHarness harness = CreateSoftwareLaunchHarness(
                catalog,
                choices,
                dialog,
                details);

            await harness.ViewModel.LoadAsync(cancellationToken);
            LibraryCardViewModel card =
                Assert.Single(harness.ViewModel.Items);
            await harness.ViewModel.SelectAsync(
                card,
                cancellationToken);
            harness.ViewModel.Inspector.SelectedSoftwareLaunchEntry =
                harness.ViewModel.Inspector.SoftwareLaunchEntryRows[1];

            await harness.ViewModel.ReviewSelectedSoftwareLaunchEntryCommand
                .ExecuteAsync(null)
                .WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);

            Assert.Equal(1, choices.Calls);
            Assert.Equal(0, dialog.ReviewCalls);
            Assert.Equal(0, dialog.ShowCalls);
            Assert.Null(
                harness.ViewModel.Inspector.SelectedSoftwareLaunchEntry);
            Assert.Equal(
                strings.Get(UiTextKey.LibrarySoftwareLaunchChanged),
                harness.ViewModel.SoftwareLaunchReviewStatusMessage);
        }
    }

    [Fact]
    public async Task Entry_review_rejects_stale_exception_and_clears_selection()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        Guid assetId =
            Guid.Parse("71000000-0000-4000-8000-000000000004");
        IUiStringProvider strings =
            UiStringTestData.FromResources("zh-Hans");
        (SoftwareLaunchErrorCode Code, string ExpectedKey)[] cases =
        [
            (SoftwareLaunchErrorCode.StaleMetadata,
                UiTextKey.LibrarySoftwareLaunchChanged),
            (SoftwareLaunchErrorCode.StaleLifecycle,
                UiTextKey.LibrarySoftwareLaunchChanged),
            (SoftwareLaunchErrorCode.NotFound,
                UiTextKey.LibrarySoftwareLaunchUnavailable),
            (SoftwareLaunchErrorCode.Inactive,
                UiTextKey.LibrarySoftwareLaunchUnavailable)
        ];

        foreach ((SoftwareLaunchErrorCode code, string expectedKey) in cases)
        {
            LibraryAssetDetailsDto details = SoftwareDetails(
                assetId,
                "Read-Failure-" + code,
                metadataVersion: 7);
            SoftwareLaunchCatalogSnapshot snapshot =
                ValidSoftwareLaunchSnapshot(
                    assetId,
                    metadataVersion: 7,
                    lifecycleVersion: 3,
                    new(0, "alpha/info.exe", [], "alpha"),
                    new(1, "beta/info.exe", [], "beta"));
            var catalog = new FixedSoftwareCatalogReader(snapshot);
            var choices = new RecordingSoftwareLaunchChoiceReader
            {
                Error = new SoftwareLaunchException(code)
            };
            var dialog = new RecordingSoftwareLaunchDialogService();
            ViewModelHarness harness = CreateSoftwareLaunchHarness(
                catalog,
                choices,
                dialog,
                details);

            await harness.ViewModel.LoadAsync(cancellationToken);
            LibraryCardViewModel card =
                Assert.Single(harness.ViewModel.Items);
            await harness.ViewModel.SelectAsync(
                card,
                cancellationToken);
            harness.ViewModel.Inspector.SelectedSoftwareLaunchEntry =
                harness.ViewModel.Inspector.SoftwareLaunchEntryRows[1];

            await harness.ViewModel.ReviewSelectedSoftwareLaunchEntryCommand
                .ExecuteAsync(null)
                .WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);

            Assert.Equal(0, dialog.ReviewCalls);
            Assert.Equal(0, dialog.ShowCalls);
            Assert.Null(
                harness.ViewModel.Inspector.SelectedSoftwareLaunchEntry);
            Assert.Equal(
                strings.Get(expectedKey),
                harness.ViewModel.SoftwareLaunchReviewStatusMessage);
        }
    }

    [Fact]
    public async Task Late_entry_review_result_does_not_overwrite_a_newer_row_selection()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        Guid assetId =
            Guid.Parse("71000000-0000-4000-8000-000000000005");
        LibraryAssetDetailsDto details = SoftwareDetails(
            assetId,
            "Late-Choice-Package",
            metadataVersion: 7);
        SoftwareLaunchCatalogSnapshot snapshot =
            ValidSoftwareLaunchSnapshot(
                assetId,
                metadataVersion: 7,
                lifecycleVersion: 3,
                new(0, "alpha/info.exe", [], "alpha"),
                new(1, "beta/info.exe", [], "beta"));
        var catalog = new FixedSoftwareCatalogReader(snapshot);
        var choices = new BlockingSoftwareLaunchChoiceReader(
            new SoftwareLaunchChoices(
                assetId,
                7,
                3,
                [new(0, "info.exe"), new(1, "info.exe")]),
            ignoreCancellation: true);
        var dialog = new RecordingSoftwareLaunchDialogService();
        ViewModelHarness harness = CreateSoftwareLaunchHarness(
            catalog,
            choices,
            dialog,
            details);

        await harness.ViewModel.LoadAsync(cancellationToken);
        LibraryCardViewModel card =
            Assert.Single(harness.ViewModel.Items);
        await harness.ViewModel.SelectAsync(
            card,
            cancellationToken);
        SoftwareLaunchEntryRowViewModel first =
            harness.ViewModel.Inspector.SoftwareLaunchEntryRows[0];
        SoftwareLaunchEntryRowViewModel second =
            harness.ViewModel.Inspector.SoftwareLaunchEntryRows[1];
        harness.ViewModel.Inspector.SelectedSoftwareLaunchEntry = second;

        Task review = harness.ViewModel
            .ReviewSelectedSoftwareLaunchEntryCommand
            .ExecuteAsync(null);
        await choices.Started.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            cancellationToken);

        Assert.True(harness.ViewModel.IsBusy);
        Assert.False(
            harness.ViewModel.ReviewSelectedSoftwareLaunchEntryCommand
                .CanExecute(null));
        Assert.False(
            harness.ViewModel.OpenSoftwareLaunchCommand.CanExecute(null));
        Task duplicate = harness.ViewModel
            .ReviewSelectedSoftwareLaunchEntryCommand
            .ExecuteAsync(null);
        harness.ViewModel.Inspector.SelectedSoftwareLaunchEntry = first;
        choices.Release.TrySetResult();
        await Task.WhenAll(review, duplicate).WaitAsync(
            TimeSpan.FromSeconds(5),
            cancellationToken);

        Assert.Equal(1, choices.Calls);
        Assert.Equal(0, dialog.ReviewCalls);
        Assert.Equal(0, dialog.ShowCalls);
        Assert.Same(
            first,
            harness.ViewModel.Inspector.SelectedSoftwareLaunchEntry);
        Assert.False(harness.ViewModel.IsBusy);
        Assert.True(
            harness.ViewModel.ReviewSelectedSoftwareLaunchEntryCommand
                .CanExecute(null));
    }

    [Fact]
    public async Task Late_review_dialog_result_does_not_publish_failure_or_status_to_a_new_selection()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        Guid assetId =
            Guid.Parse("71000000-0000-4000-8000-000000000012");
        LibraryAssetDetailsDto details = SoftwareDetails(
            assetId,
            "Late-Dialog-Package",
            metadataVersion: 7);
        SoftwareLaunchCatalogSnapshot snapshot =
            ValidSoftwareLaunchSnapshot(
                assetId,
                metadataVersion: 7,
                lifecycleVersion: 3,
                new(0, "alpha/info.exe", [], "alpha"),
                new(1, "beta/info.exe", [], "beta"));
        var catalog = new FixedSoftwareCatalogReader(snapshot);
        var choices = new RecordingSoftwareLaunchChoiceReader(
            new SoftwareLaunchChoices(
                assetId,
                7,
                3,
                [new(0, "info.exe"), new(1, "info.exe")]));
        var dialogStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseDialog = new TaskCompletionSource<SoftwareLaunchDialogResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var dialog = new RecordingSoftwareLaunchDialogService
        {
            ReviewHandler = async (_, _) =>
            {
                dialogStarted.TrySetResult();
                return await releaseDialog.Task;
            }
        };
        ViewModelHarness harness = CreateSoftwareLaunchHarness(
            catalog,
            choices,
            dialog,
            details);

        await harness.ViewModel.LoadAsync(cancellationToken);
        LibraryCardViewModel card =
            Assert.Single(harness.ViewModel.Items);
        await harness.ViewModel.SelectAsync(
            card,
            cancellationToken);
        SoftwareLaunchEntryRowViewModel first =
            harness.ViewModel.Inspector.SoftwareLaunchEntryRows[0];
        SoftwareLaunchEntryRowViewModel second =
            harness.ViewModel.Inspector.SoftwareLaunchEntryRows[1];
        harness.ViewModel.Inspector.SelectedSoftwareLaunchEntry = second;

        Task review = harness.ViewModel
            .ReviewSelectedSoftwareLaunchEntryCommand
            .ExecuteAsync(null);
        await dialogStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            cancellationToken);
        Assert.Contains(
            "2. info.exe",
            harness.ViewModel.SoftwareLaunchReviewStatusMessage);

        harness.ViewModel.Inspector.SelectedSoftwareLaunchEntry = first;
        var staleFailure = new InvalidOperationException("stale");
        releaseDialog.TrySetResult(new SoftwareLaunchDialogResult(
            Started: false,
            Existing: false,
            Cancelled: true,
            ErrorCode: null,
            Failure: staleFailure,
            FailureHolders: [staleFailure],
            StartAttempts: Array.Empty<
                SoftwareLaunchAttemptObservation>()));
        await review.WaitAsync(
            TimeSpan.FromSeconds(5),
            cancellationToken);

        Assert.Equal(1, dialog.ReviewCalls);
        Assert.Equal(0, dialog.ShowCalls);
        Assert.Same(
            first,
            harness.ViewModel.Inspector.SelectedSoftwareLaunchEntry);
        Assert.Equal(
            string.Empty,
            harness.ViewModel.SoftwareLaunchReviewStatusMessage);
        Assert.Equal(
            string.Empty,
            harness.ViewModel.SoftwareLaunchStatusMessage);
        Assert.Null(harness.ViewModel.LastSoftwareLaunchFailure);
        Assert.Contains(
            harness.ViewModel.SoftwareLaunchFailureHolders,
            item => ReferenceEquals(item, staleFailure));
    }

    [Fact]
    public async Task Refresh_and_close_revoke_the_selected_launch_entry()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        Guid assetId =
            Guid.Parse("71000000-0000-4000-8000-000000000006");
        LibraryAssetDetailsDto details = SoftwareDetails(
            assetId,
            "Refresh-Entry-Package",
            metadataVersion: 7);
        SoftwareLaunchCatalogSnapshot snapshot =
            ValidSoftwareLaunchSnapshot(
                assetId,
                metadataVersion: 7,
                lifecycleVersion: 3,
                new(0, "alpha/info.exe", [], "alpha"),
                new(1, "beta/info.exe", [], "beta"));
        var catalog = new FixedSoftwareCatalogReader(snapshot);
        var choices = new RecordingSoftwareLaunchChoiceReader(
            new SoftwareLaunchChoices(
                assetId,
                7,
                3,
                [new(0, "info.exe"), new(1, "info.exe")]));
        var dialog = new RecordingSoftwareLaunchDialogService();
        ViewModelHarness harness = CreateSoftwareLaunchHarness(
            catalog,
            choices,
            dialog,
            details);

        await harness.ViewModel.LoadAsync(cancellationToken);
        LibraryCardViewModel card =
            Assert.Single(harness.ViewModel.Items);
        await harness.ViewModel.SelectAsync(
            card,
            cancellationToken);
        harness.ViewModel.Inspector.SelectedSoftwareLaunchEntry =
            harness.ViewModel.Inspector.SoftwareLaunchEntryRows[1];
        Assert.True(
            harness.ViewModel.ReviewSelectedSoftwareLaunchEntryCommand
                .CanExecute(null));

        await harness.ViewModel.RefreshCommand
            .ExecuteAsync(null)
            .WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);

        Assert.Null(
            harness.ViewModel.Inspector.SelectedSoftwareLaunchEntry);
        Assert.False(
            harness.ViewModel.ReviewSelectedSoftwareLaunchEntryCommand
                .CanExecute(null));
        Assert.Equal(
            Visibility.Collapsed,
            harness.ViewModel.SoftwareLaunchReviewStatusVisibility);

        harness.ViewModel.Inspector.SelectedSoftwareLaunchEntry =
            harness.ViewModel.Inspector.SoftwareLaunchEntryRows[1];
        Assert.True(
            harness.ViewModel.ReviewSelectedSoftwareLaunchEntryCommand
                .CanExecute(null));

        harness.ViewModel.CancelSoftwareLaunchReview();

        Assert.Null(
            harness.ViewModel.Inspector.SelectedSoftwareLaunchEntry);
        Assert.False(
            harness.ViewModel.ReviewSelectedSoftwareLaunchEntryCommand
                .CanExecute(null));
        Assert.Equal(
            Visibility.Collapsed,
            harness.ViewModel.SoftwareLaunchReviewStatusVisibility);
    }

    [Fact]
    public async Task Old_row_is_rejected_and_new_package_same_ordinal_uses_new_identity()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        Guid firstAssetId =
            Guid.Parse("71000000-0000-4000-8000-000000000007");
        Guid secondAssetId =
            Guid.Parse("71000000-0000-4000-8000-000000000008");
        LibraryAssetDetailsDto firstDetails = SoftwareDetails(
            firstAssetId,
            "First-Package",
            metadataVersion: 7);
        LibraryAssetDetailsDto secondDetails = SoftwareDetails(
            secondAssetId,
            "Second-Package",
            metadataVersion: 9);
        SoftwareLaunchCatalogEntry[] entries =
        [
            new(0, "alpha/info.exe", [], "alpha"),
            new(1, "beta/info.exe", [], "beta")
        ];
        SoftwareLaunchCatalogSnapshot firstSnapshot =
            ValidSoftwareLaunchSnapshot(
                firstAssetId,
                metadataVersion: 7,
                lifecycleVersion: 3,
                entries);
        SoftwareLaunchCatalogSnapshot firstUpdatedSnapshot =
            ValidSoftwareLaunchSnapshot(
                firstAssetId,
                metadataVersion: 8,
                lifecycleVersion: 3,
                entries);
        SoftwareLaunchCatalogSnapshot secondSnapshot =
            ValidSoftwareLaunchSnapshot(
                secondAssetId,
                metadataVersion: 9,
                lifecycleVersion: 3,
                entries);
        var snapshots = new List<SoftwareLaunchCatalogSnapshot>
        {
            firstSnapshot,
            secondSnapshot
        };
        var catalog = new MultiSoftwareCatalogReader(snapshots);
        var choices = new RecordingSoftwareLaunchChoiceReader(
            new SoftwareLaunchChoices(
                firstAssetId,
                7,
                3,
                [new(0, "info.exe"), new(1, "info.exe")]));
        var dialog = new RecordingSoftwareLaunchDialogService();
        ViewModelHarness harness = CreateSoftwareLaunchHarness(
            catalog,
            choices,
            dialog,
            firstDetails,
            secondDetails);

        await harness.ViewModel.LoadAsync(cancellationToken);
        LibraryCardViewModel firstCard = harness.ViewModel.Items.Single(
            item => item.Id == firstAssetId);
        await harness.ViewModel.SelectAsync(
            firstCard,
            cancellationToken);
        SoftwareLaunchEntryRowViewModel staleRow =
            harness.ViewModel.Inspector.SoftwareLaunchEntryRows[1];
        harness.ViewModel.Inspector.SelectedSoftwareLaunchEntry =
            staleRow;

        harness.Query.Details[0] = firstDetails with
        {
            Card = firstDetails.Card with { MetadataVersion = 8 }
        };
        snapshots[0] = firstUpdatedSnapshot;
        await harness.ViewModel.RefreshCommand
            .ExecuteAsync(null)
            .WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);

        Assert.Null(
            harness.ViewModel.Inspector.SelectedSoftwareLaunchEntry);
        Assert.DoesNotContain(
            harness.ViewModel.Inspector.SoftwareLaunchEntryRows,
            row => ReferenceEquals(row, staleRow));
        harness.ViewModel.Inspector.SelectedSoftwareLaunchEntry =
            staleRow;
        Assert.False(
            harness.ViewModel.ReviewSelectedSoftwareLaunchEntryCommand
                .CanExecute(null));
        int callsBeforeStaleReview = choices.Calls;
        await harness.ViewModel.ReviewSelectedSoftwareLaunchEntryCommand
            .ExecuteAsync(null)
            .WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
        Assert.Equal(callsBeforeStaleReview, choices.Calls);
        Assert.Equal(0, dialog.ReviewCalls);
        Assert.Equal(0, dialog.ShowCalls);

        LibraryCardViewModel secondCard = harness.ViewModel.Items.Single(
            item => item.Id == secondAssetId);
        await harness.ViewModel.SelectAsync(
            secondCard,
            cancellationToken);
        choices.Result = new SoftwareLaunchChoices(
            secondAssetId,
            9,
            3,
            [new(0, "info.exe"), new(1, "info.exe")]);
        harness.ViewModel.Inspector.SelectedSoftwareLaunchEntry =
            harness.ViewModel.Inspector.SoftwareLaunchEntryRows[1];
        await harness.ViewModel.ReviewSelectedSoftwareLaunchEntryCommand
            .ExecuteAsync(null)
            .WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);

        Assert.Equal(
            (secondAssetId, 9L, 3L),
            choices.Requests[^1]);
        SoftwareLaunchEntryBinding binding =
            Assert.Single(dialog.ReviewBindings);
        Assert.Equal(
            new SoftwareLaunchTarget(secondAssetId, 9, 3),
            binding.Target);
        Assert.Equal(1, binding.Ordinal);
        Assert.Equal("info.exe", binding.SafeLabel);
    }

    [Fact]
    public async Task Catalog_snapshot_versions_and_identity_gate_entry_review()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        Guid assetId =
            Guid.Parse("71000000-0000-4000-8000-000000000009");
        Guid otherId =
            Guid.Parse("71000000-0000-4000-8000-000000000098");
        LibraryAssetDetailsDto details = SoftwareDetails(
            assetId,
            "Catalog-Version-Gate",
            metadataVersion: 7);
        SoftwareLaunchCatalogEntry[] entries =
        [
            new(0, "alpha/info.exe", [], "alpha"),
            new(1, "beta/info.exe", [], "beta")
        ];
        IUiStringProvider strings =
            UiStringTestData.FromResources("zh-Hans");

        var lifecycleMismatch = CreateInspector(
            new RecordingMetadataService(),
            new RecordingPreviewResolver(),
            new FixedSoftwareCatalogReader(SoftwareSnapshot(
                assetId,
                metadataVersion: 7,
                manifest: [],
                launchEntries: entries,
                lifecycleVersion: 2)),
            strings);
        Assert.True(await lifecycleMismatch.TryLoadAsync(
            details,
            cancellationToken));
        Assert.False(lifecycleMismatch.HasLoadedSoftwareCatalogSnapshot);
        Assert.Empty(lifecycleMismatch.SoftwareLaunchEntryRows);
        Assert.Equal(
            Visibility.Collapsed,
            lifecycleMismatch.SoftwareLaunchReviewVisibility);
        Assert.Equal(
            strings.Get(UiTextKey.SoftwareCatalogSourceChanged),
            lifecycleMismatch.SoftwareCatalogStatusMessage);

        var wrongPackage = CreateInspector(
            new RecordingMetadataService(),
            new RecordingPreviewResolver(),
            new FixedSoftwareCatalogReader(SoftwareSnapshot(
                assetId,
                metadataVersion: 7,
                manifest: [],
                launchEntries: entries,
                packageId: otherId)),
            strings);
        Assert.True(await wrongPackage.TryLoadAsync(
            details,
            cancellationToken));
        Assert.False(wrongPackage.HasLoadedSoftwareCatalogSnapshot);
        Assert.Equal(
            strings.Get(UiTextKey.SoftwareCatalogUnavailable),
            wrongPackage.SoftwareCatalogStatusMessage);

        var inactivePackage = CreateInspector(
            new RecordingMetadataService(),
            new RecordingPreviewResolver(),
            new FixedSoftwareCatalogReader(SoftwareSnapshot(
                assetId,
                metadataVersion: 7,
                manifest: [],
                launchEntries: entries,
                isActive: false)),
            strings);
        Assert.True(await inactivePackage.TryLoadAsync(
            details,
            cancellationToken));
        Assert.True(inactivePackage.HasLoadedSoftwareCatalogSnapshot);
        Assert.Equal(2, inactivePackage.SoftwareLaunchEntryRows.Count);
        Assert.Equal(
            Visibility.Collapsed,
            inactivePackage.SoftwareLaunchReviewVisibility);
        inactivePackage.SelectedSoftwareLaunchEntry =
            inactivePackage.SoftwareLaunchEntryRows[1];
        Assert.False(
            inactivePackage.CanReviewSelectedSoftwareLaunchEntry());
    }

    [Fact]
    public async Task Entry_review_surfaces_binding_mismatch_without_default_launch()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        Guid assetId =
            Guid.Parse("71000000-0000-4000-8000-000000000010");
        LibraryAssetDetailsDto details = SoftwareDetails(
            assetId,
            "Binding-Mismatch-Package",
            metadataVersion: 7);
        SoftwareLaunchCatalogSnapshot snapshot =
            ValidSoftwareLaunchSnapshot(
                assetId,
                metadataVersion: 7,
                lifecycleVersion: 3,
                new(0, "alpha/info.exe", [], "alpha"),
                new(1, "beta/info.exe", [], "beta"));
        var catalog = new FixedSoftwareCatalogReader(snapshot);
        var choices = new RecordingSoftwareLaunchChoiceReader(
            new SoftwareLaunchChoices(
                assetId,
                7,
                3,
                [new(0, "info.exe"), new(1, "info.exe")]));
        var dialog = new RecordingSoftwareLaunchDialogService(
            reviewResult: new SoftwareLaunchDialogResult(
                Started: false,
                Existing: false,
                Cancelled: false,
                ErrorCode:
                    WindowsSoftwareLaunchDialogService
                        .EntryBindingChangedCode,
                Failure: null,
                FailureHolders: Array.Empty<Exception>(),
                StartAttempts: Array.Empty<
                    SoftwareLaunchAttemptObservation>()));
        ViewModelHarness harness = CreateSoftwareLaunchHarness(
            catalog,
            choices,
            dialog,
            details);
        IUiStringProvider strings =
            UiStringTestData.FromResources("zh-Hans");

        await harness.ViewModel.LoadAsync(cancellationToken);
        LibraryCardViewModel card =
            Assert.Single(harness.ViewModel.Items);
        await harness.ViewModel.SelectAsync(
            card,
            cancellationToken);
        harness.ViewModel.Inspector.SelectedSoftwareLaunchEntry =
            harness.ViewModel.Inspector.SoftwareLaunchEntryRows[1];

        await harness.ViewModel.ReviewSelectedSoftwareLaunchEntryCommand
            .ExecuteAsync(null)
            .WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);

        Assert.Equal(1, dialog.ReviewCalls);
        Assert.Equal(0, dialog.ShowCalls);
        Assert.Null(
            harness.ViewModel.Inspector.SelectedSoftwareLaunchEntry);
        Assert.Equal(
            strings.Get(UiTextKey.LibrarySoftwareLaunchChanged),
            harness.ViewModel.SoftwareLaunchReviewStatusMessage);
        Assert.Equal(
            strings.Get(UiTextKey.LibrarySoftwareLaunchChanged),
            harness.ViewModel.SoftwareLaunchStatusMessage);
    }

    [Fact]
    public async Task Original_launch_action_remains_unbound_and_does_not_require_a_selected_entry()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        Guid assetId =
            Guid.Parse("71000000-0000-4000-8000-000000000011");
        LibraryAssetDetailsDto details = SoftwareDetails(
            assetId,
            "Original-Launch-Package",
            metadataVersion: 7);
        SoftwareLaunchCatalogSnapshot snapshot =
            ValidSoftwareLaunchSnapshot(
                assetId,
                metadataVersion: 7,
                lifecycleVersion: 3,
                new(0, "alpha/info.exe", [], "alpha"),
                new(1, "beta/info.exe", [], "beta"));
        var catalog = new FixedSoftwareCatalogReader(snapshot);
        var choices = new RecordingSoftwareLaunchChoiceReader();
        var dialog = new RecordingSoftwareLaunchDialogService();
        ViewModelHarness harness = CreateSoftwareLaunchHarness(
            catalog,
            choices,
            dialog,
            details);

        await harness.ViewModel.LoadAsync(cancellationToken);
        LibraryCardViewModel card =
            Assert.Single(harness.ViewModel.Items);
        await harness.ViewModel.SelectAsync(
            card,
            cancellationToken);

        Assert.True(
            harness.ViewModel.OpenSoftwareLaunchCommand.CanExecute(null));
        Assert.False(
            harness.ViewModel.ReviewSelectedSoftwareLaunchEntryCommand
                .CanExecute(null));
        await harness.ViewModel.OpenSoftwareLaunchCommand
            .ExecuteAsync(null)
            .WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);

        Assert.Equal(1, dialog.ShowCalls);
        Assert.Equal(0, dialog.ReviewCalls);
        Assert.Equal(0, choices.Calls);
        Assert.Equal(
            new SoftwareLaunchTarget(assetId, 7, 3),
            Assert.Single(dialog.ShowTargets));
        Assert.Equal(
            new SoftwareLaunchPackageDisplay(
                assetId,
                7,
                3,
                "Original-Launch-Package",
                "Original-Launch-Package"),
            Assert.Single(dialog.ShowPackages));
    }

    [Fact]
    public async Task Launch_confirmation_receives_frozen_package_display_and_registered_filename()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        Guid assetId =
            Guid.Parse("71000000-0000-4000-8000-000000000012");
        LibraryAssetDetailsDto details = SoftwareDetails(
            assetId,
            "Registered-Name.zip",
            metadataVersion: 7,
            displayName: "Friendly Package Display");
        SoftwareLaunchCatalogSnapshot snapshot =
            ValidSoftwareLaunchSnapshot(
                assetId,
                metadataVersion: 7,
                lifecycleVersion: 3,
                new SoftwareLaunchCatalogEntry(
                    0,
                    "alpha/info.exe",
                    [],
                    "alpha"));
        var dialog = new RecordingSoftwareLaunchDialogService();
        ViewModelHarness harness = CreateSoftwareLaunchHarness(
            new FixedSoftwareCatalogReader(snapshot),
            new RecordingSoftwareLaunchChoiceReader(),
            dialog,
            details);

        await harness.ViewModel.LoadAsync(cancellationToken);
        LibraryCardViewModel card =
            Assert.Single(harness.ViewModel.Items);
        await harness.ViewModel.SelectAsync(card, cancellationToken);
        await harness.ViewModel.OpenSoftwareLaunchCommand
            .ExecuteAsync(null)
            .WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);

        Assert.Equal(1, dialog.ShowCalls);
        Assert.Equal(
            new SoftwareLaunchPackageDisplay(
                assetId,
                7,
                3,
                "Friendly Package Display",
                "Registered-Name.zip"),
            Assert.Single(dialog.ShowPackages));
    }

    [Fact]
    public async Task Entry_review_does_not_open_after_visible_package_names_change_while_choices_load()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        Guid assetId =
            Guid.Parse("71000000-0000-4000-8000-000000000013");
        LibraryAssetDetailsDto details = SoftwareDetails(
            assetId,
            "Original-Name.zip",
            metadataVersion: 7,
            displayName: "Original Display");
        SoftwareLaunchCatalogSnapshot snapshot =
            ValidSoftwareLaunchSnapshot(
                assetId,
                metadataVersion: 7,
                lifecycleVersion: 3,
                new(0, "alpha/info.exe", [], "alpha"),
                new(1, "beta/info.exe", [], "beta"));
        var choices = new BlockingSoftwareLaunchChoiceReader(
            new SoftwareLaunchChoices(
                assetId,
                7,
                3,
                [new(0, "info.exe"), new(1, "info.exe")]));
        var dialog = new RecordingSoftwareLaunchDialogService();
        ViewModelHarness harness = CreateSoftwareLaunchHarness(
            new FixedSoftwareCatalogReader(snapshot),
            choices,
            dialog,
            details);

        await harness.ViewModel.LoadAsync(cancellationToken);
        LibraryCardViewModel card =
            Assert.Single(harness.ViewModel.Items);
        await harness.ViewModel.SelectAsync(card, cancellationToken);
        harness.ViewModel.Inspector.SelectedSoftwareLaunchEntry =
            harness.ViewModel.Inspector.SoftwareLaunchEntryRows[1];

        Task review = harness.ViewModel.ReviewSelectedSoftwareLaunchEntryCommand
            .ExecuteAsync(null);
        await choices.Started.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            cancellationToken);
        card.Update(card.Card with { DisplayName = "Changed During Load" });
        choices.Release.TrySetResult();
        await review.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);

        Assert.Equal(1, choices.Calls);
        Assert.Equal(0, dialog.ReviewCalls);
        Assert.Equal(0, dialog.ShowCalls);
        Assert.Empty(dialog.ReviewPackages);
        Assert.Empty(harness.ViewModel.SoftwareLaunchStartAttempts);
    }

    private static LibraryInspectorViewModel CreateInspector(
        IMetadataEditorService metadataService,
        IMediaPreviewResolver preview,
        ISoftwareLaunchCatalogReader? softwareCatalog = null,
        IUiStringProvider? strings = null,
        ISoftwareLaunchHistoryReader? softwareLaunchHistory = null,
        IRecentSoftwareImportLookupService? softwareImportLookup = null)
    {
        var editor = new MetadataEditorViewModel(
            metadataService,
            new ImmediateDebounceScheduler(),
            UiStringTestData.FromResources("zh-Hans"));
        return new LibraryInspectorViewModel(
            editor,
            preview,
            softwareCatalog: softwareCatalog,
            strings: strings,
            softwareLaunchHistory: softwareLaunchHistory,
            softwareImportLookup: softwareImportLookup);
    }

    private static SoftwareLaunchCatalogSnapshot SoftwareSnapshot(
        Guid assetId,
        long metadataVersion,
        IReadOnlyList<SoftwareLaunchManifestEntry> manifest,
        IReadOnlyList<SoftwareLaunchCatalogEntry> launchEntries,
        Guid? importOperationId = null,
        Guid? packageId = null,
        Guid? mediaAssetId = null,
        bool isActive = true,
        long lifecycleVersion = 3) =>
        new(
            packageId ?? assetId,
            mediaAssetId ?? assetId,
            isActive,
            metadataVersion,
            lifecycleVersion,
            importOperationId ?? Guid.NewGuid(),
            Guid.NewGuid(),
            new string('D', 64),
            "software/sample",
            new string('E', 64),
            payloadVersion: 1,
            manifest,
            launchEntries);

    private static SoftwareLaunchCatalogSnapshot ValidSoftwareLaunchSnapshot(
        Guid assetId,
        long metadataVersion,
        long lifecycleVersion,
        params SoftwareLaunchCatalogEntry[] launchEntries)
    {
        const string fileSha =
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
        var manifestPaths = new SortedDictionary<string, SoftwareEntryKind>(
            StringComparer.Ordinal);
        foreach (SoftwareLaunchCatalogEntry launch in launchEntries)
        {
            AddSoftwareManifestPath(
                manifestPaths,
                launch.RelativeFile,
                SoftwareEntryKind.File);
            if (launch.RelativeWorkingDirectory.Length != 0)
            {
                AddSoftwareManifestPath(
                    manifestPaths,
                    launch.RelativeWorkingDirectory,
                    SoftwareEntryKind.Directory);
            }
        }
        SoftwareLaunchManifestEntry[] manifest = manifestPaths
            .Select((item, ordinal) => new SoftwareLaunchManifestEntry(
                ordinal,
                item.Key,
                item.Value,
                item.Value == SoftwareEntryKind.File ? 1 : 0,
                item.Value == SoftwareEntryKind.File ? fileSha : null))
            .ToArray();
        string payloadSha = SoftwareTargetPayloadPlanner.ComputePayloadSha256(
            manifest.Select(entry => new SoftwareTargetPayloadEntry(
                entry.RelativePath,
                entry.Kind,
                entry.Length,
                entry.Sha256?.ToUpperInvariant())).ToArray());
        Guid publicationId = Guid.Parse(
            "01234567-89ab-cdef-0123-456789abcdef");
        string payloadPath =
            ".tracefold-software-publication-"
            + "0123456789ABCDEF0123456789ABCDEF"
            + "/payload";
        return new SoftwareLaunchCatalogSnapshot(
            assetId,
            assetId,
            isActive: true,
            metadataVersion,
            lifecycleVersion,
            Guid.Parse("33333333-3333-3333-3333-333333333333"),
            publicationId,
            new string('B', 64),
            payloadPath,
            payloadSha,
            payloadVersion: 1,
            manifest,
            launchEntries);
    }

    private static void AddSoftwareManifestPath(
        IDictionary<string, SoftwareEntryKind> entries,
        string path,
        SoftwareEntryKind kind)
    {
        string[] parts = path.Split('/');
        int directoryCount = kind == SoftwareEntryKind.Directory
            ? parts.Length
            : parts.Length - 1;
        for (int length = 1; length <= directoryCount; length++)
        {
            entries[string.Join('/', parts.Take(length))] =
                SoftwareEntryKind.Directory;
        }
        if (kind == SoftwareEntryKind.File)
            entries[path] = SoftwareEntryKind.File;
    }

    private static RecentSoftwareImportRow SoftwareImportRow(
        Guid operationId,
        Guid packageId,
        SoftwarePackageSourceKind sourceKind,
        SoftwareSourceCleanupState sourceCleanupState) =>
        new(
            operationId.ToString("D"),
            operationId,
            packageId,
            DateTimeOffset.Parse("2026-12-06T10:00:00Z"),
            DateTimeOffset.Parse("2026-12-06T10:01:00Z"),
            SoftwareImportState.Committed,
            SoftwareImportCommitKnowledge.Confirmed,
            RecentSoftwareImportResultState.CommittedConfirmed,
            ErrorCode: null,
            IssueCodes: [],
            RegisteredDisplayName: "Safe registered name",
            NavigableLibraryAssetId: packageId)
        {
            SourceCleanupState = sourceCleanupState,
            SourceKind = sourceKind
        };

    private static ViewModelHarness CreateHarness(
        params LibraryAssetDetailsDto[] details) =>
        CreateHarnessCore(
            softwareCatalog: null,
            softwareLaunchChoiceReader: null,
            softwareLaunchDialog: null,
            details);

    private static ViewModelHarness CreateSoftwareLaunchHarness(
        ISoftwareLaunchCatalogReader softwareCatalog,
        ISoftwareLaunchChoiceReader softwareLaunchChoiceReader,
        ISoftwareLaunchDialogService softwareLaunchDialog,
        params LibraryAssetDetailsDto[] details) =>
        CreateHarnessCore(
            softwareCatalog,
            softwareLaunchChoiceReader,
            softwareLaunchDialog,
            details);

    private static ViewModelHarness CreateHarnessCore(
        ISoftwareLaunchCatalogReader? softwareCatalog,
        ISoftwareLaunchChoiceReader? softwareLaunchChoiceReader,
        ISoftwareLaunchDialogService? softwareLaunchDialog,
        params LibraryAssetDetailsDto[] details)
    {
        IUiStringProvider strings =
            UiStringTestData.FromResources("zh-Hans");
        var query = new RecordingLibraryQueryService(details);
        var preview = new RecordingPreviewResolver();
        foreach (LibraryAssetDetailsDto detail in details)
        {
            preview.Add(new PreviewDescriptor(
                detail.Card.MediaKind,
                detail.Card.ActualFilename,
                Exists: true,
                detail.Card.Id,
                detail.Card.ActualFilename));
        }
        var metadata = new RecordingMetadataService();
        LibraryInspectorViewModel inspector = CreateInspector(
            metadata,
            preview,
            softwareCatalog,
            softwareCatalog is null ? null : strings);
        var missingRecords = new FixedMissingRecordService();
        LibraryMissingRecordsViewModel missingSelection =
            new(strings);
        var filter = new LibraryFilterViewModel(
            new EmptyTaxonomySearchService(),
            strings);
        var batchEditor = Stub<ILibraryBatchEditorService>(
            (method, _) => method.Name == "get_UndoState"
                ? LibraryBatchUndoState.Unavailable
                : DefaultProxyResult(method));
        var coordinator = new MediaOperationCoordinator();
        var viewModel = new LibraryViewModel(
            query,
            missingRecords,
            new FixedSortPreferenceService(),
            new LibrarySelectionViewModel(),
            missingSelection,
            filter,
            inspector,
            Stub<IAssetRevealService>(),
            preview,
            Stub<ILibraryBatchEditDialogService>(),
            Stub<ILibraryMissingRecordDialogService>(),
            batchEditor,
            Stub<ILibraryActivityNotifier>(),
            new ImmediateDispatcher(),
            strings,
            Stub<IExplicitComicFolderImportService>(
                (method, _) =>
                    method.Name == "get_CoordinationStatus"
                        ? InboxExclusiveWorkStatus.Idle
                        : DefaultProxyResult(method)),
            Stub<IFolderPicker>(),
            Stub<IThumbnailPresentationLoader>(),
            coordinator,
            softwareLaunchDialog: softwareLaunchDialog,
            softwareLaunchChoiceReader: softwareLaunchChoiceReader);
        return new ViewModelHarness(viewModel, query, preview);
    }

    private static LibraryAssetDetailsDto SoftwareDetails(
        Guid? id = null,
        string filename = "S1-Import-Tree",
        long metadataVersion = 2,
        string? displayName = null) =>
        Details(
            MediaKind.Software,
            filename,
            id,
            LibraryAssetEntryKind.SoftwarePackage,
            LibraryStorageRoot.Software,
            metadataVersion,
            displayName);

    private static LibraryAssetDetailsDto Details(
        MediaKind mediaKind,
        string filename,
        Guid? id = null,
        LibraryAssetEntryKind entryKind = LibraryAssetEntryKind.File,
        LibraryStorageRoot storageRoot = LibraryStorageRoot.Library,
        long metadataVersion = 2,
        string? displayName = null)
    {
        Guid assetId =
            id ?? Guid.Parse("AAAAAAAA-BBBB-4CCC-8DDD-EEEEEEEEEEEE");
        var card = new LibraryAssetDto(
            assetId,
            filename,
            displayName ?? filename,
            mediaKind,
            DateTimeOffset.Parse("2026-11-25T00:00:00Z"),
            MetadataVersion: metadataVersion,
            LifecycleVersion: 3,
            LifecycleState: LibraryLifecycleState.Active,
            EntryKind: entryKind,
            StorageRoot: storageRoot);
        var owner = new MetadataOwner(
            MetadataOwnerKind.MediaAsset,
            assetId);
        return new LibraryAssetDetailsDto(
            card,
            new MetadataDocument(
                owner,
                displayName ?? filename,
                [],
                null,
                [],
                2),
            125,
            new string('A', 64));
    }

    private sealed class ReadOnlyContextFactory(string databasePath) :
        IDbContextFactory<MediaDesktopDbContext>,
        IReadOnlyDiagnosticDbContextFactory
    {
        public MediaDesktopDbContext CreateDbContext() =>
            new(
                new DbContextOptionsBuilder<MediaDesktopDbContext>()
                    .UseSqlite(
                        new SqliteConnectionStringBuilder
                        {
                            DataSource = databasePath,
                            Mode = SqliteOpenMode.ReadOnly,
                            Pooling = false
                        }.ToString())
                    .Options);

        Task<MediaDesktopDbContext>
            IDbContextFactory<MediaDesktopDbContext>.CreateDbContextAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(CreateDbContext());
        }

        ValueTask<MediaDesktopDbContext>
            IReadOnlyDiagnosticDbContextFactory.CreateDbContextAsync(
                CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(CreateDbContext());
        }
    }

    private static T Stub<T>(
        Func<MethodInfo, object?[]?, object?>? handler = null)
        where T : class
    {
        T proxy = DispatchProxy.Create<T, DispatchStub<T>>();
        ((DispatchStub<T>)(object)proxy).Handler =
            handler ?? ((method, _) => DefaultProxyResult(method));
        return proxy;
    }

    private static object? DefaultProxyResult(MethodInfo method)
    {
        Type returnType = method.ReturnType;
        if (returnType == typeof(void))
            return null;
        if (returnType == typeof(Task))
            return Task.CompletedTask;
        if (returnType.IsGenericType
            && returnType.GetGenericTypeDefinition() == typeof(Task<>))
        {
            Type resultType = returnType.GetGenericArguments()[0];
            object? result = resultType.IsValueType
                ? Activator.CreateInstance(resultType)
                : null;
            return typeof(Task)
                .GetMethod(nameof(Task.FromResult))!
                .MakeGenericMethod(resultType)
                .Invoke(null, [result]);
        }
        if (returnType.IsValueType)
            return Activator.CreateInstance(returnType);
        return null;
    }

    public class DispatchStub<T> : DispatchProxy
        where T : class
    {
        public Func<MethodInfo, object?[]?, object?> Handler { get; set; } =
            static (_, _) => null;

        protected override object? Invoke(
            MethodInfo? targetMethod,
            object?[]? args) =>
            targetMethod is null
                ? null
                : Handler(targetMethod, args);
    }

    private sealed record ViewModelHarness(
        LibraryViewModel ViewModel,
        RecordingLibraryQueryService Query,
        RecordingPreviewResolver Preview);

    private sealed class ImmediateDispatcher : IUiDispatcher
    {
        public void Enqueue(Action callback) => callback();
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

    private sealed class EmptyTaxonomySearchService : ITaxonomySearchService
    {
        public Task<IReadOnlyList<TaxonomyTermDto>> SearchAsync(
            TaxonomyKind kind,
            string? query,
            CancellationToken cancellationToken)
        {
            _ = kind;
            _ = query;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<TaxonomyTermDto>>([]);
        }
    }

    private sealed class FixedSortPreferenceService
        : ILibrarySortPreferenceService
    {
        public Task<LibrarySortPreference> LoadAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(LibrarySortPreference.Default);
        }

        public Task<string?> SaveAsync(
            LibrarySortPreference preference,
            CancellationToken cancellationToken)
        {
            _ = preference;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<string?>(null);
        }
    }

    private sealed class FixedMissingRecordService
        : ILibraryMissingRecordService
    {
        public Task<LibraryMissingRecordListDto> SearchAsync(
            LibraryMissingRecordQuery query,
            CancellationToken cancellationToken)
        {
            _ = query;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(
                new LibraryMissingRecordListDto(null, 0, []));
        }

        public Task<LibraryRemoveMissingResult> RemoveAsync(
            LibraryRemoveMissingRequest request,
            CancellationToken cancellationToken)
        {
            _ = request;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(
                new LibraryRemoveMissingResult(false, "not_supported"));
        }
    }

    private sealed class RecordingLibraryQueryService
        : ILibraryQueryService
    {
        private readonly LibraryAssetDetailsDto[] _details;

        public LibraryAssetDetailsDto[] Details => _details;

        public RecordingLibraryQueryService(
            LibraryAssetDetailsDto[] details)
        {
            _details = details;
        }

        public Task<IReadOnlyList<LibraryAssetDto>> SearchAsync(
            LibraryQuery query,
            CancellationToken cancellationToken)
        {
            _ = query;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<LibraryAssetDto>>(
                _details.Select(details => details.Card).ToArray());
        }

        public Task<LibraryAssetDetailsDto?> GetDetailsAsync(
            Guid assetId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<LibraryAssetDetailsDto?>(
                _details.FirstOrDefault(
                    details => details.Card.Id == assetId));
        }
    }

    private sealed class RecordingMetadataService : IMetadataEditorService
    {
        public MetadataOwner? LastLoadedOwner { get; private set; }

        public Task<MetadataDocument?> LoadAsync(
            MetadataOwner owner,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LastLoadedOwner = owner;
            return Task.FromResult<MetadataDocument?>(
                new MetadataDocument(owner, "metadata", [], null, [], 2));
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
                new MetadataSaveResult(true, 3, null));
        }
    }

    private sealed class FixedSoftwareCatalogReader(
        SoftwareLaunchCatalogSnapshot snapshot)
        : ISoftwareLaunchCatalogReader
    {
        public SoftwareLaunchCatalogSnapshot Snapshot { get; set; } =
            snapshot;

        public int Calls { get; private set; }

        public ValueTask<SoftwareLaunchCatalogSnapshot?> ReadAsync(
            Guid packageId,
            Guid mediaAssetId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            SoftwareLaunchCatalogSnapshot current = Snapshot;
            return ValueTask.FromResult<SoftwareLaunchCatalogSnapshot?>(
                packageId == current.PackageId
                && mediaAssetId == current.MediaAssetId
                    ? current
                    : null);
        }
    }

    private sealed class RecordingSoftwareLaunchChoiceReader(
        SoftwareLaunchChoices? result = null)
        : ISoftwareLaunchChoiceReader
    {
        public SoftwareLaunchChoices? Result { get; set; } = result;

        public Exception? Error { get; set; }

        public int Calls { get; private set; }

        public List<(Guid AssetId, long MetadataVersion, long LifecycleVersion)>
            Requests { get; } = [];

        public ValueTask<SoftwareLaunchChoices> ReadAsync(
            Guid assetId,
            long expectedMetadataVersion,
            long expectedLifecycleVersion,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            Requests.Add((assetId, expectedMetadataVersion,
                expectedLifecycleVersion));
            if (Error is not null)
                return ValueTask.FromException<SoftwareLaunchChoices>(Error);
            return ValueTask.FromResult(
                Result ?? throw new InvalidOperationException(
                    "The software launch choice result was not configured."));
        }
    }

    private sealed class BlockingSoftwareLaunchChoiceReader(
        SoftwareLaunchChoices result,
        bool ignoreCancellation = false)
        : ISoftwareLaunchChoiceReader
    {
        public TaskCompletionSource Started { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public int Calls { get; private set; }

        public async ValueTask<SoftwareLaunchChoices> ReadAsync(
            Guid assetId,
            long expectedMetadataVersion,
            long expectedLifecycleVersion,
            CancellationToken cancellationToken)
        {
            _ = assetId;
            _ = expectedMetadataVersion;
            _ = expectedLifecycleVersion;
            Calls++;
            Started.TrySetResult();
            if (ignoreCancellation)
                await Release.Task;
            else
                await Release.Task.WaitAsync(cancellationToken);
            return result;
        }
    }

    private sealed class RecordingSoftwareLaunchDialogService(
        SoftwareLaunchDialogResult? showResult = null,
        SoftwareLaunchDialogResult? reviewResult = null)
        : ISoftwareLaunchDialogService
    {
        public bool IsAvailable { get; set; } = true;

        public SoftwareLaunchDialogResult ShowResult { get; set; } =
            showResult ?? CancelledLaunchResult();

        public SoftwareLaunchDialogResult ReviewResult { get; set; } =
            reviewResult ?? CancelledLaunchResult();

        public Func<SoftwareLaunchEntryBinding, CancellationToken, Task<
            SoftwareLaunchDialogResult>>? ReviewHandler { get; set; }

        public int ShowCalls { get; private set; }

        public int ReviewCalls { get; private set; }

        public List<SoftwareLaunchTarget> ShowTargets { get; } = [];

        public List<SoftwareLaunchPackageDisplay> ShowPackages { get; } = [];

        public List<SoftwareLaunchEntryBinding> ReviewBindings { get; } = [];

        public List<SoftwareLaunchPackageDisplay> ReviewPackages { get; } = [];

        public Task<SoftwareLaunchDialogResult> ShowAsync(
            SoftwareLaunchTarget target,
            SoftwareLaunchPackageDisplay package,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ShowCalls++;
            ShowTargets.Add(target);
            ShowPackages.Add(package);
            return Task.FromResult(ShowResult);
        }

        public async Task<SoftwareLaunchDialogResult> ShowEntryReviewAsync(
            SoftwareLaunchEntryBinding binding,
            SoftwareLaunchPackageDisplay package,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReviewCalls++;
            ReviewBindings.Add(binding);
            ReviewPackages.Add(package);
            if (ReviewHandler is not null)
                return await ReviewHandler(binding, cancellationToken);
            return ReviewResult;
        }

        private static SoftwareLaunchDialogResult CancelledLaunchResult() =>
            new(
                Started: false,
                Existing: false,
                Cancelled: true,
                ErrorCode: null,
                Failure: null,
                FailureHolders: Array.Empty<Exception>(),
                StartAttempts: Array.Empty<
                    SoftwareLaunchAttemptObservation>());
    }

    private sealed class NullSoftwareCatalogReader
        : ISoftwareLaunchCatalogReader
    {
        public ValueTask<SoftwareLaunchCatalogSnapshot?> ReadAsync(
            Guid packageId,
            Guid mediaAssetId,
            CancellationToken cancellationToken)
        {
            _ = packageId;
            _ = mediaAssetId;
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult<
                SoftwareLaunchCatalogSnapshot?>(null);
        }
    }

    private sealed class ThrowingSoftwareCatalogReader(
        Exception exception)
        : ISoftwareLaunchCatalogReader
    {
        public ValueTask<SoftwareLaunchCatalogSnapshot?> ReadAsync(
            Guid packageId,
            Guid mediaAssetId,
            CancellationToken cancellationToken)
        {
            _ = packageId;
            _ = mediaAssetId;
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromException<
                SoftwareLaunchCatalogSnapshot?>(exception);
        }
    }

    private sealed class BlockingSoftwareCatalogReader(
        SoftwareLaunchCatalogSnapshot snapshot)
        : ISoftwareLaunchCatalogReader
    {
        public TaskCompletionSource Started { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public async ValueTask<SoftwareLaunchCatalogSnapshot?> ReadAsync(
            Guid packageId,
            Guid mediaAssetId,
            CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            return packageId == snapshot.PackageId
                && mediaAssetId == snapshot.MediaAssetId
                    ? snapshot
                    : null;
        }
    }

    private sealed class MultiSoftwareCatalogReader(
        IReadOnlyList<SoftwareLaunchCatalogSnapshot> snapshots)
        : ISoftwareLaunchCatalogReader
    {
        public ValueTask<SoftwareLaunchCatalogSnapshot?> ReadAsync(
            Guid packageId,
            Guid mediaAssetId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult<
                SoftwareLaunchCatalogSnapshot?>(
                snapshots.SingleOrDefault(snapshot =>
                    snapshot.PackageId == packageId
                    && snapshot.MediaAssetId == mediaAssetId));
        }
    }

    private sealed class FixedSoftwareImportLookup(
        Guid expectedOperationId,
        RecentSoftwareImportRow? row)
        : IRecentSoftwareImportLookupService
    {
        public int Calls { get; private set; }

        public Task<RecentSoftwareImportRow?> ReadByOperationIdAsync(
            Guid importOperationId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.Equal(expectedOperationId, importOperationId);
            Calls++;
            return Task.FromResult(row);
        }
    }

    private sealed class BlockingSoftwareImportLookup(
        RecentSoftwareImportRow row)
        : IRecentSoftwareImportLookupService
    {
        public TaskCompletionSource Started { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<RecentSoftwareImportRow?>
            ReadByOperationIdAsync(
                Guid importOperationId,
                CancellationToken cancellationToken)
        {
            Assert.Equal(
                row.ImportOperationId,
                importOperationId);
            Started.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            return row;
        }
    }

    private sealed class ThrowingSoftwareImportLookup(
        Exception exception)
        : IRecentSoftwareImportLookupService
    {
        public Task<RecentSoftwareImportRow?> ReadByOperationIdAsync(
            Guid importOperationId,
            CancellationToken cancellationToken)
        {
            _ = importOperationId;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromException<RecentSoftwareImportRow?>(
                exception);
        }
    }

    private sealed class CancelThenSucceedSoftwareImportLookup(
        RecentSoftwareImportRow row)
        : IRecentSoftwareImportLookupService
    {
        public int Calls { get; private set; }
        public TaskCompletionSource FirstStarted { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<RecentSoftwareImportRow?>
            ReadByOperationIdAsync(
                Guid importOperationId,
                CancellationToken cancellationToken)
        {
            Assert.Equal(
                row.ImportOperationId,
                importOperationId);
            Calls++;
            if (Calls == 1)
            {
                FirstStarted.TrySetResult();
                await Task.Delay(
                    Timeout.InfiniteTimeSpan,
                    cancellationToken);
            }
            return row;
        }
    }

    private sealed class FixedSoftwareLaunchHistoryReader(
        Guid assetId,
        SoftwareLaunchHistoryObservation observation)
        : ISoftwareLaunchHistoryReader
    {
        public Task<SoftwareLaunchHistoryObservation> ReadRecentAsync(
            Guid packageId,
            Guid mediaAssetId,
            int maximumRecords,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.Equal(assetId, packageId);
            Assert.Equal(assetId, mediaAssetId);
            Assert.Equal(20, maximumRecords);
            return Task.FromResult(observation);
        }
    }

    private sealed class ThrowingSoftwareLaunchHistoryReader(
        Exception exception)
        : ISoftwareLaunchHistoryReader
    {
        public Task<SoftwareLaunchHistoryObservation> ReadRecentAsync(
            Guid packageId,
            Guid mediaAssetId,
            int maximumRecords,
            CancellationToken cancellationToken)
        {
            _ = packageId;
            _ = mediaAssetId;
            _ = maximumRecords;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromException<SoftwareLaunchHistoryObservation>(
                exception);
        }
    }

    private sealed class BlockingSoftwareLaunchHistoryReader(
        SoftwareLaunchHistoryObservation observation)
        : ISoftwareLaunchHistoryReader
    {
        public TaskCompletionSource Started { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<SoftwareLaunchHistoryObservation> ReadRecentAsync(
            Guid packageId,
            Guid mediaAssetId,
            int maximumRecords,
            CancellationToken cancellationToken)
        {
            _ = packageId;
            _ = mediaAssetId;
            _ = maximumRecords;
            Started.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            return observation;
        }
    }

    private sealed class BlockingOlderSoftwareLaunchHistoryReader
        : ISoftwareLaunchHistoryPagedReader
    {
        private static readonly DateTimeOffset Timestamp =
            DateTimeOffset.Parse("2026-12-06T11:00:00Z");

        public BlockingOlderSoftwareLaunchHistoryReader(
            Guid firstPackageId,
            Guid secondPackageId)
        {
            FirstPackageId = firstPackageId;
            SecondPackageId = secondPackageId;
            FirstId = Guid.Parse(
                "84000000-0000-4000-8000-000000000101");
            OlderId = Guid.Parse(
                "84000000-0000-4000-8000-000000000102");
            SecondId = Guid.Parse(
                "84000000-0000-4000-8000-000000000201");
        }

        public Guid FirstPackageId { get; }
        public Guid SecondPackageId { get; }
        public Guid FirstId { get; }
        public Guid OlderId { get; }
        public Guid SecondId { get; }
        public TaskCompletionSource OlderStarted { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseOlder { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<SoftwareLaunchHistoryPage> ReadPageAsync(
            Guid packageId,
            Guid mediaAssetId,
            int maximumRecords,
            SoftwareLaunchHistoryCursor? after,
            CancellationToken cancellationToken)
        {
            Assert.Equal(packageId, mediaAssetId);
            Assert.Equal(20, maximumRecords);
            cancellationToken.ThrowIfCancellationRequested();
            if (packageId == FirstPackageId)
            {
                SoftwareLaunchHistoryEntry first = Entry(
                    FirstId,
                    Timestamp);
                if (after is null)
                {
                    return new SoftwareLaunchHistoryPage(
                        HasMore: true,
                        [first],
                        new SoftwareLaunchHistoryCursor(
                            first.UpdatedAtUtc,
                            first.LaunchId));
                }
                OlderStarted.TrySetResult();
                await ReleaseOlder.Task.WaitAsync(cancellationToken);
                return new SoftwareLaunchHistoryPage(
                    HasMore: false,
                    [Entry(OlderId, Timestamp.AddSeconds(-1))],
                    NextCursor: null);
            }
            if (packageId == SecondPackageId && after is null)
            {
                return new SoftwareLaunchHistoryPage(
                    HasMore: false,
                    [Entry(SecondId, Timestamp.AddMinutes(1))],
                    NextCursor: null);
            }
            throw new InvalidOperationException(
                "Unexpected paged history request.");
        }

        public async Task<SoftwareLaunchHistoryObservation> ReadRecentAsync(
            Guid packageId,
            Guid mediaAssetId,
            int maximumRecords,
            CancellationToken cancellationToken)
        {
            SoftwareLaunchHistoryPage page = await ReadPageAsync(
                packageId,
                mediaAssetId,
                maximumRecords,
                after: null,
                cancellationToken);
            return new SoftwareLaunchHistoryObservation(
                page.HasMore,
                page.Entries);
        }

        private static SoftwareLaunchHistoryEntry Entry(
            Guid launchId,
            DateTimeOffset updatedAtUtc) =>
            new(
                launchId,
                LaunchOrdinal: 0,
                SoftwareLaunchLedgerState.Exited,
                Revision: 1,
                updatedAtUtc.AddMinutes(-1),
                updatedAtUtc);
    }

    private sealed class FlakyOlderSoftwareLaunchHistoryReader(
        Guid packageId)
        : ISoftwareLaunchHistoryPagedReader
    {
        private static readonly DateTimeOffset Timestamp =
            DateTimeOffset.Parse("2026-12-06T11:00:00Z");
        private readonly SoftwareLaunchHistoryEntry[] _entries =
            Enumerable.Range(1, 25)
                .Select(index => new SoftwareLaunchHistoryEntry(
                    Guid.Parse(
                        "85000000-0000-4000-8000-"
                        + index.ToString(
                            "D12",
                            System.Globalization.CultureInfo.InvariantCulture)),
                    LaunchOrdinal: index % 2,
                    SoftwareLaunchLedgerState.Exited,
                    Revision: 1,
                    Timestamp.AddSeconds(index - 1),
                    Timestamp.AddSeconds(index)))
                .OrderByDescending(entry => entry.UpdatedAtUtc.UtcTicks)
                .ToArray();

        public int LoadMoreCalls { get; private set; }
        public int OlderCount => 5;

        public Task<SoftwareLaunchHistoryPage> ReadPageAsync(
            Guid requestedPackageId,
            Guid mediaAssetId,
            int maximumRecords,
            SoftwareLaunchHistoryCursor? after,
            CancellationToken cancellationToken)
        {
            Assert.Equal(packageId, requestedPackageId);
            Assert.Equal(packageId, mediaAssetId);
            Assert.Equal(20, maximumRecords);
            cancellationToken.ThrowIfCancellationRequested();
            SoftwareLaunchHistoryEntry[] selected = _entries
                .Where(entry => after is null
                    || entry.UpdatedAtUtc.UtcTicks
                        < after.UpdatedAtUtc.UtcTicks
                    || (entry.UpdatedAtUtc.UtcTicks
                            == after.UpdatedAtUtc.UtcTicks
                        && string.CompareOrdinal(
                            entry.LaunchId.ToString("D").ToUpperInvariant(),
                            after.LaunchId.ToString("D").ToUpperInvariant())
                            < 0))
                .ToArray();
            if (after is not null)
            {
                LoadMoreCalls++;
                if (LoadMoreCalls == 1)
                {
                    return Task.FromException<SoftwareLaunchHistoryPage>(
                        new InvalidOperationException(
                            "First older-history request fails."));
                }
            }
            SoftwareLaunchHistoryEntry[] page = selected
                .Take(maximumRecords)
                .ToArray();
            bool hasMore = selected.Length > maximumRecords;
            return Task.FromResult(new SoftwareLaunchHistoryPage(
                hasMore,
                page,
                hasMore
                    ? new SoftwareLaunchHistoryCursor(
                        page[^1].UpdatedAtUtc,
                        page[^1].LaunchId)
                    : null));
        }

        public async Task<SoftwareLaunchHistoryObservation> ReadRecentAsync(
            Guid requestedPackageId,
            Guid mediaAssetId,
            int maximumRecords,
            CancellationToken cancellationToken)
        {
            SoftwareLaunchHistoryPage page = await ReadPageAsync(
                requestedPackageId,
                mediaAssetId,
                maximumRecords,
                after: null,
                cancellationToken);
            return new SoftwareLaunchHistoryObservation(
                page.HasMore,
                page.Entries);
        }
    }

    private sealed class OrdinalSoftwareLaunchHistoryReader(
        Guid packageId)
        : ISoftwareLaunchHistoryPagedReader,
          ISoftwareLaunchHistoryOrdinalPagedReader
    {
        private static readonly DateTimeOffset Timestamp =
            DateTimeOffset.Parse("2026-12-06T11:00:00Z");
        private readonly SoftwareLaunchHistoryEntry[] _entries =
            Enumerable.Range(1, 25)
                .SelectMany(index => new[]
                {
                    Entry(
                        "86000000-0000-4000-8000-"
                        + index.ToString(
                            "D12",
                            System.Globalization.CultureInfo.InvariantCulture),
                        launchOrdinal: 1,
                        Timestamp.AddSeconds(index)),
                    Entry(
                        "87000000-0000-4000-8000-"
                        + index.ToString(
                            "D12",
                            System.Globalization.CultureInfo.InvariantCulture),
                        launchOrdinal: 2,
                        Timestamp.AddSeconds(index + 100))
                })
                .OrderByDescending(entry => entry.UpdatedAtUtc.UtcTicks)
                .ToArray();
        private readonly List<int> _ordinalRequests = [];

        public bool FailNextOrdinalPage { get; set; }
        public bool FailNextOrdinalFirstPage { get; set; }
        public bool FailNextWholeFirstPage { get; set; }
        public bool ReturnWrongOrdinalOnce { get; set; }
        public int? HoldOrdinal { get; set; }
        public TaskCompletionSource OrdinalStarted { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource OrdinalRelease { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        public IReadOnlyList<int> OrdinalRequests
        {
            get
            {
                lock (_ordinalRequests)
                    return _ordinalRequests.ToArray();
            }
        }

        public Task<SoftwareLaunchHistoryPage> ReadPageAsync(
            Guid requestedPackageId,
            Guid mediaAssetId,
            int maximumRecords,
            SoftwareLaunchHistoryCursor? after,
            CancellationToken cancellationToken)
        {
            if (after is null && FailNextWholeFirstPage)
            {
                FailNextWholeFirstPage = false;
                return Task.FromException<SoftwareLaunchHistoryPage>(
                    new InvalidOperationException(
                        "Synthetic whole-package page failure."));
            }
            return Page(
                requestedPackageId,
                mediaAssetId,
                maximumRecords,
                after,
                _entries,
                cancellationToken);
        }

        public async Task<SoftwareLaunchHistoryPage> ReadOrdinalPageAsync(
            Guid requestedPackageId,
            Guid mediaAssetId,
            int launchOrdinal,
            int maximumRecords,
            SoftwareLaunchHistoryCursor? after,
            CancellationToken cancellationToken)
        {
            lock (_ordinalRequests)
                _ordinalRequests.Add(launchOrdinal);
            if (HoldOrdinal == launchOrdinal)
            {
                HoldOrdinal = null;
                OrdinalStarted.TrySetResult();
                await OrdinalRelease.Task.WaitAsync(cancellationToken);
            }
            if (after is not null && FailNextOrdinalPage)
            {
                FailNextOrdinalPage = false;
                throw new InvalidOperationException(
                    "Synthetic filtered history page failure.");
            }
            if (after is null && FailNextOrdinalFirstPage)
            {
                FailNextOrdinalFirstPage = false;
                throw new InvalidOperationException(
                    "Synthetic filtered first-page failure.");
            }

            SoftwareLaunchHistoryEntry[] selected = _entries
                .Where(entry => entry.LaunchOrdinal == launchOrdinal)
                .ToArray();
            if (ReturnWrongOrdinalOnce)
            {
                ReturnWrongOrdinalOnce = false;
                selected = selected
                    .Select(entry => entry with
                    {
                        LaunchOrdinal = launchOrdinal == 1 ? 2 : 1
                    })
                    .ToArray();
            }
            return await Page(
                requestedPackageId,
                mediaAssetId,
                maximumRecords,
                after,
                selected,
                cancellationToken);
        }

        public async Task<SoftwareLaunchHistoryObservation> ReadRecentAsync(
            Guid requestedPackageId,
            Guid mediaAssetId,
            int maximumRecords,
            CancellationToken cancellationToken)
        {
            SoftwareLaunchHistoryPage page = await ReadPageAsync(
                requestedPackageId,
                mediaAssetId,
                maximumRecords,
                after: null,
                cancellationToken);
            return new SoftwareLaunchHistoryObservation(
                page.HasMore,
                page.Entries);
        }

        private Task<SoftwareLaunchHistoryPage> Page(
            Guid requestedPackageId,
            Guid mediaAssetId,
            int maximumRecords,
            SoftwareLaunchHistoryCursor? after,
            IEnumerable<SoftwareLaunchHistoryEntry> entries,
            CancellationToken cancellationToken)
        {
            Assert.Equal(packageId, requestedPackageId);
            Assert.Equal(packageId, mediaAssetId);
            Assert.Equal(20, maximumRecords);
            cancellationToken.ThrowIfCancellationRequested();
            SoftwareLaunchHistoryEntry[] selected = entries
                .Where(entry => after is null
                    || entry.UpdatedAtUtc.UtcTicks
                        < after.UpdatedAtUtc.UtcTicks
                    || (entry.UpdatedAtUtc.UtcTicks
                            == after.UpdatedAtUtc.UtcTicks
                        && string.CompareOrdinal(
                            entry.StoredLaunchId
                                ?? entry.LaunchId
                                    .ToString("D")
                                    .ToUpperInvariant(),
                            after.StoredLaunchId
                                ?? after.LaunchId
                                    .ToString("D")
                                    .ToUpperInvariant()) < 0))
                .ToArray();
            SoftwareLaunchHistoryEntry[] page = selected
                .Take(maximumRecords)
                .ToArray();
            bool hasMore = selected.Length > maximumRecords;
            return Task.FromResult(new SoftwareLaunchHistoryPage(
                hasMore,
                page,
                hasMore
                    ? new SoftwareLaunchHistoryCursor(
                        page[^1].UpdatedAtUtc,
                        page[^1].LaunchId,
                        page[^1].StoredLaunchId)
                    : null));
        }

        private static SoftwareLaunchHistoryEntry Entry(
            string launchId,
            int launchOrdinal,
            DateTimeOffset updatedAtUtc) =>
            new(
                Guid.Parse(launchId),
                launchOrdinal,
                SoftwareLaunchLedgerState.Exited,
                Revision: 1,
                updatedAtUtc.AddMinutes(-1),
                updatedAtUtc,
                launchId.ToUpperInvariant());
    }

    private sealed record StatusSoftwareRequest(
        Guid PackageId,
        int? LaunchOrdinal,
        SoftwareLaunchLedgerState? State,
        SoftwareLaunchHistoryCursor? After,
        int MaximumRecords);

    private sealed class StatusSoftwareLaunchHistoryReader(
        Guid packageId)
        : ISoftwareLaunchHistoryPagedReader,
          ISoftwareLaunchHistoryOrdinalPagedReader,
          ISoftwareLaunchHistoryStatusPagedReader
    {
        private static readonly DateTimeOffset Timestamp =
            DateTimeOffset.Parse("2026-12-06T11:00:00Z");
        private readonly List<SoftwareLaunchHistoryEntry> _entries =
            BuildEntries().ToList();
        private readonly List<StatusSoftwareRequest> _requests = [];
        private readonly object _gate = new();
        private bool _holdNext;
        private bool _heldFailOnRelease;
        private TaskCompletionSource? _heldStarted;
        private TaskCompletionSource? _heldRelease;

        public bool FailNextStatusOlderPage { get; set; }
        public bool ReturnWrongStateOnce { get; set; }

        public IReadOnlyList<StatusSoftwareRequest> Requests
        {
            get
            {
                lock (_gate)
                    return _requests.ToArray();
            }
        }

        public void HoldNextStatusRequest(bool failOnRelease = false)
        {
            lock (_gate)
            {
                _holdNext = true;
                _heldFailOnRelease = failOnRelease;
                _heldStarted = new(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                _heldRelease = new(
                    TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }

        public Task WaitForHeldRequest()
        {
            lock (_gate)
            {
                return (_heldStarted
                    ?? throw new InvalidOperationException(
                        "No held status request was requested.")).Task;
            }
        }

        public void ReleaseHeldRequest()
        {
            TaskCompletionSource release;
            lock (_gate)
            {
                release = _heldRelease
                    ?? throw new InvalidOperationException(
                        "No held status request exists.");
            }
            release.TrySetResult();
        }

        public Guid AddNewerNotStarted(int sequence)
        {
            SoftwareLaunchHistoryEntry entry = Entry(
                id: 900 + sequence,
                launchOrdinal: 1,
                SoftwareLaunchLedgerState.NotStarted,
                Timestamp.AddHours(5).AddSeconds(sequence));
            lock (_gate)
            {
                _entries.Add(entry);
            }
            return entry.LaunchId;
        }

        public Task<SoftwareLaunchHistoryPage> ReadPageAsync(
            Guid requestedPackageId,
            Guid mediaAssetId,
            int maximumRecords,
            SoftwareLaunchHistoryCursor? after,
            CancellationToken cancellationToken) =>
            ReadCoreAsync(
                requestedPackageId,
                mediaAssetId,
                launchOrdinal: null,
                state: null,
                maximumRecords,
                after,
                cancellationToken);

        public Task<SoftwareLaunchHistoryPage> ReadOrdinalPageAsync(
            Guid requestedPackageId,
            Guid mediaAssetId,
            int launchOrdinal,
            int maximumRecords,
            SoftwareLaunchHistoryCursor? after,
            CancellationToken cancellationToken) =>
            ReadCoreAsync(
                requestedPackageId,
                mediaAssetId,
                launchOrdinal,
                state: null,
                maximumRecords,
                after,
                cancellationToken);

        public Task<SoftwareLaunchHistoryPage> ReadStatusPageAsync(
            Guid requestedPackageId,
            Guid mediaAssetId,
            SoftwareLaunchLedgerState state,
            int maximumRecords,
            SoftwareLaunchHistoryCursor? after,
            CancellationToken cancellationToken) =>
            ReadCoreAsync(
                requestedPackageId,
                mediaAssetId,
                launchOrdinal: null,
                state,
                maximumRecords,
                after,
                cancellationToken);

        public Task<SoftwareLaunchHistoryPage> ReadOrdinalStatusPageAsync(
            Guid requestedPackageId,
            Guid mediaAssetId,
            int launchOrdinal,
            SoftwareLaunchLedgerState state,
            int maximumRecords,
            SoftwareLaunchHistoryCursor? after,
            CancellationToken cancellationToken) =>
            ReadCoreAsync(
                requestedPackageId,
                mediaAssetId,
                launchOrdinal,
                state,
                maximumRecords,
                after,
                cancellationToken);

        public async Task<SoftwareLaunchHistoryObservation> ReadRecentAsync(
            Guid requestedPackageId,
            Guid mediaAssetId,
            int maximumRecords,
            CancellationToken cancellationToken)
        {
            SoftwareLaunchHistoryPage page = await ReadPageAsync(
                requestedPackageId,
                mediaAssetId,
                maximumRecords,
                after: null,
                cancellationToken);
            return new SoftwareLaunchHistoryObservation(
                page.HasMore,
                page.Entries);
        }

        private async Task<SoftwareLaunchHistoryPage> ReadCoreAsync(
            Guid requestedPackageId,
            Guid mediaAssetId,
            int? launchOrdinal,
            SoftwareLaunchLedgerState? state,
            int maximumRecords,
            SoftwareLaunchHistoryCursor? after,
            CancellationToken cancellationToken)
        {
            Assert.Equal(packageId, requestedPackageId);
            Assert.Equal(packageId, mediaAssetId);
            Assert.Equal(20, maximumRecords);
            cancellationToken.ThrowIfCancellationRequested();
            Task? held = null;
            bool failAfterHeld = false;
            SoftwareLaunchHistoryEntry[] snapshot;
            lock (_gate)
            {
                _requests.Add(new(
                    requestedPackageId,
                    launchOrdinal,
                    state,
                    after,
                    maximumRecords));
                snapshot = _entries.ToArray();
                if (_holdNext)
                {
                    _holdNext = false;
                    failAfterHeld = _heldFailOnRelease;
                    held = _heldRelease!.Task;
                    _heldStarted!.TrySetResult();
                }
            }
            if (state is not null
                && after is not null
                && FailNextStatusOlderPage)
            {
                FailNextStatusOlderPage = false;
                throw new InvalidOperationException(
                    "Synthetic status page failure.");
            }
            SoftwareLaunchHistoryEntry[] selected = snapshot
                .Where(entry => launchOrdinal is null
                    || entry.LaunchOrdinal == launchOrdinal)
                .Where(entry => state is null
                    || entry.State == state)
                .Where(entry => after is null
                    || entry.UpdatedAtUtc.UtcTicks
                        < after.UpdatedAtUtc.UtcTicks
                    || (entry.UpdatedAtUtc.UtcTicks
                            == after.UpdatedAtUtc.UtcTicks
                        && string.CompareOrdinal(
                            entry.StoredLaunchId
                                ?? entry.LaunchId
                                    .ToString("D")
                                    .ToUpperInvariant(),
                            after.StoredLaunchId
                                ?? after.LaunchId
                                    .ToString("D")
                                    .ToUpperInvariant()) < 0))
                .OrderByDescending(
                    entry => entry.UpdatedAtUtc.UtcTicks)
                .ThenByDescending(
                    entry => entry.StoredLaunchId
                        ?? entry.LaunchId
                            .ToString("D")
                            .ToUpperInvariant(),
                    StringComparer.Ordinal)
                .ToArray();
            if (state is not null && ReturnWrongStateOnce)
            {
                ReturnWrongStateOnce = false;
                selected = selected
                    .Select(entry => entry with
                    {
                        State = SoftwareLaunchLedgerState.Running
                    })
                    .ToArray();
            }
            SoftwareLaunchHistoryEntry[] page = selected
                .Take(maximumRecords)
                .ToArray();
            bool hasMore = selected.Length > maximumRecords;
            SoftwareLaunchHistoryPage response = new(
                hasMore,
                page,
                hasMore
                    ? new SoftwareLaunchHistoryCursor(
                        page[^1].UpdatedAtUtc,
                        page[^1].LaunchId,
                        page[^1].StoredLaunchId)
                    : null);
            if (held is not null)
            {
                await held.WaitAsync(cancellationToken);
                if (failAfterHeld)
                {
                    throw new InvalidOperationException(
                        "Synthetic stale status failure.");
                }
            }
            return response;
        }

        private static SoftwareLaunchHistoryEntry[] BuildEntries()
        {
            var entries = new List<SoftwareLaunchHistoryEntry>();
            int id = 1;
            for (int index = 1; index <= 22; index++)
            {
                entries.Add(Entry(
                    id++,
                    launchOrdinal: 0,
                    SoftwareLaunchLedgerState.Exited,
                    Timestamp.AddSeconds(index)));
            }
            foreach (SoftwareLaunchLedgerState state in new[]
                {
                    SoftwareLaunchLedgerState.Starting,
                    SoftwareLaunchLedgerState.CreatedSuspended,
                    SoftwareLaunchLedgerState.Running,
                    SoftwareLaunchLedgerState.Unknown,
                    SoftwareLaunchLedgerState.NotStarted
                })
            {
                entries.Add(Entry(
                    id++,
                    launchOrdinal: 0,
                    state,
                    Timestamp.AddSeconds(id)));
            }
            for (int index = 1; index <= 23; index++)
            {
                entries.Add(Entry(
                    id++,
                    launchOrdinal: 1,
                    SoftwareLaunchLedgerState.NotStarted,
                    Timestamp.AddMinutes(10).AddSeconds(index)));
            }
            entries.Add(Entry(
                id++,
                launchOrdinal: 1,
                SoftwareLaunchLedgerState.Exited,
                Timestamp.AddHours(2)));
            entries.Add(Entry(
                id++,
                launchOrdinal: 1,
                SoftwareLaunchLedgerState.Unknown,
                Timestamp.AddHours(2).AddSeconds(1)));
            return entries
                .OrderByDescending(
                    entry => entry.UpdatedAtUtc.UtcTicks)
                .ThenByDescending(
                    entry => entry.StoredLaunchId
                        ?? entry.LaunchId
                            .ToString("D")
                            .ToUpperInvariant(),
                    StringComparer.Ordinal)
                .ToArray();
        }

        private static SoftwareLaunchHistoryEntry Entry(
            int id,
            int launchOrdinal,
            SoftwareLaunchLedgerState state,
            DateTimeOffset updatedAtUtc)
        {
            string launchIdText =
                "86000000-0000-4000-8000-"
                + id.ToString(
                    "D12",
                    System.Globalization.CultureInfo.InvariantCulture);
            return new(
                Guid.Parse(launchIdText),
                launchOrdinal,
                state,
                Revision: state == SoftwareLaunchLedgerState.Starting
                    ? 0
                    : 1,
                updatedAtUtc.AddMinutes(-1),
                updatedAtUtc,
                launchIdText.ToUpperInvariant());
        }
    }

    private sealed class RecordingPreviewResolver : IMediaPreviewResolver
    {
        private readonly Dictionary<Guid, PreviewDescriptor> _descriptors = [];

        public int ResolveCalls { get; private set; }

        public void Add(PreviewDescriptor descriptor)
        {
            if (descriptor.AssetId is Guid assetId)
                _descriptors[assetId] = descriptor;
        }

        public Task<PreviewDescriptor> ResolveAsync(
            MetadataOwner owner,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ResolveCalls++;
            if (!_descriptors.TryGetValue(owner.Id, out PreviewDescriptor? descriptor)
                || descriptor.MediaKind == MediaKind.Software)
            {
                return Task.FromException<PreviewDescriptor>(
                    new PreviewUnsupportedException(
                        "preview.software_package_unsupported"));
            }

            return Task.FromResult(descriptor);
        }

        public Task<IPreviewReadLease> ResolveWithReadUseAsync(
            MetadataOwner owner,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ResolveCalls++;
            if (!_descriptors.TryGetValue(owner.Id, out PreviewDescriptor? descriptor)
                || descriptor.MediaKind == MediaKind.Software)
            {
                return Task.FromException<IPreviewReadLease>(
                    new PreviewUnsupportedException(
                        "preview.software_package_unsupported"));
            }

            return Task.FromResult<IPreviewReadLease>(
                new RecordingPreviewReadLease(descriptor));
        }
    }

    private sealed class RecordingPreviewReadLease(
        PreviewDescriptor descriptor) : IPreviewReadLease
    {
        public PreviewDescriptor Descriptor { get; } = descriptor;

        public RecordingReadUse ReadUse { get; } =
            new(descriptor.AssetId);

        ILibraryLifecycleReadUse IPreviewReadLease.ReadUse => ReadUse;

        public void EnsureActive()
        {
        }

        public ValueTask DisposeAsync() => ReadUse.DisposeAsync();
    }

    private sealed class RecordingReadUse(Guid? assetId)
        : ILibraryLifecycleReadUse
    {
        public int DisposeCalls { get; private set; }

        public LibraryLifecycleHostScope Scope { get; } = new(
            SpaceIdentityState.Assigned,
            new SpaceId(
                Guid.Parse("61616161-6161-6161-6161-616161616161")),
            Guid.Parse("62626262-6262-6262-6262-626262626262"));

        public Guid? AssetId { get; } = assetId;

        public string? NormalizedRelativePath { get; } =
            "fixture/preview.png";

        public RootIdentitySnapshot DataRoot => null!;

        public RootIdentitySnapshot? LibraryRoot => null;

        public string DatabasePath => @"T:\fixture\library.db";

        public void EnsureActive()
        {
            ObjectDisposedException.ThrowIf(DisposeCalls != 0, this);
        }

        public ValueTask DisposeAsync()
        {
            DisposeCalls++;
            return ValueTask.CompletedTask;
        }
    }
}
