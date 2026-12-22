using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Settings;
using Xunit;

namespace TraceFold.Media.Application.Tests.Library;

public sealed class LibraryQueryAvailabilityTests
{
    [Fact]
    public async Task SearchAsync_hides_only_confirmed_missing_records()
    {
        Guid[] ids = Enumerable.Range(1, 7).Select(_ => Guid.NewGuid()).ToArray();
        LibraryAssetDto[] cards =
        [
            Card(ids[0], "available.jpg"),
            Card(ids[1], "missing.jpg"),
            Card(ids[2], "unknown.jpg"),
            Card(ids[3], "root-missing.jpg"),
            Card(ids[4], "denied.jpg"),
            Card(ids[5], "io.jpg"),
            Card(ids[6], "invalid.jpg")
        ];
        var service = new LibraryQueryService(
            new FixedQueryStore(cards),
            new FixedSettingsStore(Folders()),
            new FixedAvailabilityProbe(
                LibraryAssetAvailability.Available,
                LibraryAssetAvailability.ConfirmedMissing,
                LibraryAssetAvailability.Unknown,
                LibraryAssetAvailability.RootMissing,
                LibraryAssetAvailability.AccessDenied,
                LibraryAssetAvailability.IoUnavailable,
                LibraryAssetAvailability.InvalidPath));

        IReadOnlyList<LibraryAssetDto> result = await service.SearchAsync(
            LibraryQuery.Default,
            TestContext.Current.CancellationToken);

        Assert.Equal(
            [
                ids[0], ids[2], ids[3], ids[4], ids[5], ids[6]
            ],
            result.Select(item => item.Id));
        Assert.Equal(
            [
                LibraryAssetAvailability.Available,
                LibraryAssetAvailability.Unknown,
                LibraryAssetAvailability.RootMissing,
                LibraryAssetAvailability.AccessDenied,
                LibraryAssetAvailability.IoUnavailable,
                LibraryAssetAvailability.InvalidPath
            ],
            result.Select(item => item.Availability));
    }

    [Fact]
    public async Task SearchAsync_keeps_records_as_unknown_without_settings()
    {
        LibraryAssetDto card = Card(Guid.NewGuid(), "photo.jpg");
        var service = new LibraryQueryService(
            new FixedQueryStore([card]),
            new FixedSettingsStore(null),
            new FixedAvailabilityProbe(LibraryAssetAvailability.Available));

        LibraryAssetDto result = Assert.Single(await service.SearchAsync(
            LibraryQuery.Default,
            TestContext.Current.CancellationToken));

        Assert.Equal(LibraryAssetAvailability.Unknown, result.Availability);
    }

    [Fact]
    public async Task GetDetailsAsync_returns_null_when_record_is_confirmed_missing()
    {
        LibraryAssetDto card = Card(Guid.NewGuid(), "photo.jpg");
        var service = new LibraryQueryService(
            new FixedQueryStore(
                [],
                new LibraryAssetDetailsDto(
                    card,
                    new MetadataDocument(
                        new MetadataOwner(MetadataOwnerKind.MediaAsset, card.Id),
                        null,
                        [],
                        null,
                        [],
                        2),
                    10,
                    new string('A', 64))),
            new FixedSettingsStore(Folders()),
            new FixedAvailabilityProbe(
                LibraryAssetAvailability.ConfirmedMissing));

        LibraryAssetDetailsDto? result = await service.GetDetailsAsync(
            card.Id,
            TestContext.Current.CancellationToken);

        Assert.Null(result);
    }

    private static LibraryAssetDto Card(Guid id, string relativePath) =>
        new(
            id,
            Path.GetFileName(relativePath),
            Path.GetFileName(relativePath),
            MediaKind.Image,
            DateTimeOffset.Parse("2026-10-24T12:00:00Z"),
            3,
            false,
            relativePath);

    private static LibraryFolders Folders() =>
        new(
            Path.GetFullPath(Path.Combine(Path.GetTempPath(), "inbox")),
            Path.GetFullPath(Path.Combine(Path.GetTempPath(), "library")),
            Path.GetFullPath(Path.Combine(Path.GetTempPath(), "work")));
}

public sealed class LibraryMissingRecordServiceTests
{
    [Fact]
    public async Task SearchAsync_reports_global_count_and_filters_only_display_text()
    {
        LibraryAssetDto first = Card("keep.jpg", 1);
        LibraryAssetDto second = Card("other.jpg", 1);
        var service = new LibraryMissingRecordService(
            new FixedQueryStore(
            [
                first,
                second,
                Card("available.jpg", 1),
                Card("unknown.jpg", 1),
                Card("root.jpg", 1)
            ]),
            new FixedSettingsStore(Folders()),
            new FixedAvailabilityProbe(
                LibraryAssetAvailability.ConfirmedMissing,
                LibraryAssetAvailability.ConfirmedMissing,
                LibraryAssetAvailability.Available,
                LibraryAssetAvailability.Unknown,
                LibraryAssetAvailability.RootMissing),
            new FixedRemovalStore());

        LibraryMissingRecordListDto result = await service.SearchAsync(
            new LibraryMissingRecordQuery("keep"),
            TestContext.Current.CancellationToken);

        LibraryMissingRecordDto item = Assert.Single(result.Items);
        Assert.Equal(first.Id, item.AssetId);
        Assert.Equal(first.LifecycleVersion, item.ExpectedLifecycleVersion);
        Assert.Equal(2, result.TotalCount);
        Assert.Equal(Folders().LibraryDirectory, result.ExpectedLibraryDirectory);
    }

    [Fact]
    public async Task RemoveAsync_publishes_record_removed_after_success()
    {
        var removal = new FixedRemovalStore();
        var notifier = new RecordingNotifier();
        var service = new LibraryMissingRecordService(
            new FixedQueryStore([]),
            new FixedSettingsStore(Folders()),
            new FixedAvailabilityProbe(),
            removal,
            notifier);
        Guid assetId = Guid.NewGuid();

        LibraryRemoveMissingResult result = await service.RemoveAsync(
            new LibraryRemoveMissingRequest(
                assetId,
                4,
                Folders().LibraryDirectory,
                "missing.jpg",
                1),
            TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal(assetId, Assert.Single(notifier.AssetIds));
        Assert.Equal(
            LibraryActivityKind.LibraryRecordRemoved,
            notifier.Kind);
    }

    [Fact]
    public async Task RemoveAsync_rejects_invalid_request_without_calling_store()
    {
        var removal = new FixedRemovalStore();
        var service = new LibraryMissingRecordService(
            new FixedQueryStore([]),
            new FixedSettingsStore(Folders()),
            new FixedAvailabilityProbe(),
            removal);

        LibraryRemoveMissingResult result = await service.RemoveAsync(
            new LibraryRemoveMissingRequest(
                Guid.Empty,
                0,
                Folders().LibraryDirectory,
                "../escape.jpg",
                1),
            TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Equal(
            LibraryMissingRemoveErrorCodes.InvalidRequest,
            result.ErrorCode);
        Assert.Equal(0, removal.CallCount);
    }

    [Fact]
    public async Task RemoveAsync_does_not_publish_when_the_store_rejects_removal()
    {
        var notifier = new RecordingNotifier();
        var service = new LibraryMissingRecordService(
            new FixedQueryStore([]),
            new FixedSettingsStore(Folders()),
            new FixedAvailabilityProbe(),
            new FixedRemovalStore(new LibraryRemoveMissingResult(
                false,
                LibraryMissingRemoveErrorCodes.Reappeared)),
            notifier);

        LibraryRemoveMissingResult result = await service.RemoveAsync(
            new LibraryRemoveMissingRequest(
                Guid.NewGuid(),
                4,
                Folders().LibraryDirectory,
                "missing.jpg",
                1),
            TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Empty(notifier.AssetIds);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(3L)]
    public async Task SearchAsync_preserves_actual_lifecycle_observation_including_unknown(long? lifecycleVersion)
    {
        LibraryAssetDto card = Card("missing.jpg", lifecycleVersion);
        var removal = new FixedRemovalStore();
        var service = new LibraryMissingRecordService(new FixedQueryStore([card]), new FixedSettingsStore(Folders()),
            new FixedAvailabilityProbe(LibraryAssetAvailability.ConfirmedMissing), removal);
        LibraryMissingRecordDto item = Assert.Single((await service.SearchAsync(new(null), TestContext.Current.CancellationToken)).Items);
        Assert.Equal(lifecycleVersion, item.ExpectedLifecycleVersion);
        Assert.Equal(0, removal.CallCount);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    public async Task RemoveAsync_rejects_unobserved_or_invalid_lifecycle_version_before_store(long version)
    {
        var removal = new FixedRemovalStore();
        var service = new LibraryMissingRecordService(new FixedQueryStore([]), new FixedSettingsStore(Folders()),
            new FixedAvailabilityProbe(), removal);
        var request = new LibraryRemoveMissingRequest(Guid.NewGuid(), 4, Folders().LibraryDirectory, "missing.jpg", version);
        LibraryRemoveMissingResult result = await service.RemoveAsync(request, TestContext.Current.CancellationToken);
        Assert.False(result.Succeeded);
        Assert.Equal(LibraryMissingRemoveErrorCodes.InvalidRequest, result.ErrorCode);
        Assert.Equal(0, removal.CallCount);
    }

    [Fact]
    public async Task RemoveAsync_does_not_renew_an_old_confirmation_after_active_archived_active_aba()
    {
        LibraryAssetDto initial = Card("missing.jpg", 1);
        LibraryAssetDto[] cards = [initial];
        var queries = new FixedQueryStore(cards);
        var removal = new VersionedRemovalStore(initial.Id);
        var notifier = new RecordingNotifier();
        var service = new LibraryMissingRecordService(queries, new FixedSettingsStore(Folders()),
            new FixedAvailabilityProbe(LibraryAssetAvailability.ConfirmedMissing), removal, notifier);
        LibraryMissingRecordDto captured = Assert.Single((await service.SearchAsync(new(null), TestContext.Current.CancellationToken)).Items);
        var old = new LibraryRemoveMissingRequest(captured.AssetId, captured.ExpectedMetadataVersion,
            Folders().LibraryDirectory, captured.RelativePath, Assert.IsType<long>(captured.ExpectedLifecycleVersion));
        removal.Archive();
        removal.Restore();
        cards[0] = initial with { LifecycleVersion = removal.LifecycleVersion };
        Assert.Equal(3, removal.LifecycleVersion);
        Assert.Equal(initial.MetadataVersion, cards[0].MetadataVersion);
        Assert.Equal(initial.RelativePath, cards[0].RelativePath);
        LibraryRemoveMissingResult stale = await service.RemoveAsync(old, TestContext.Current.CancellationToken);
        Assert.False(stale.Succeeded);
        Assert.Equal(LibraryMissingRemoveErrorCodes.VersionConflict, stale.ErrorCode);
        Assert.Same(old, removal.LastRequest);
        Assert.Equal(1, removal.LastRequest!.ExpectedLifecycleVersion);
        Assert.True(removal.RecordExists);
        Assert.Empty(notifier.AssetIds);
        Assert.Equal(1, queries.SearchCount);
        LibraryMissingRecordDto current = Assert.Single((await service.SearchAsync(new(null), TestContext.Current.CancellationToken)).Items);
        var fresh = new LibraryRemoveMissingRequest(current.AssetId, current.ExpectedMetadataVersion,
            Folders().LibraryDirectory, current.RelativePath, Assert.IsType<long>(current.ExpectedLifecycleVersion));
        Assert.True((await service.RemoveAsync(fresh, TestContext.Current.CancellationToken)).Succeeded);
        Assert.False(removal.RecordExists);
        Assert.Equal(initial.Id, Assert.Single(notifier.AssetIds));
    }

    private static LibraryAssetDto Card(string relativePath, long? lifecycleVersion) =>
        new(
            Guid.NewGuid(),
            Path.GetFileName(relativePath),
            Path.GetFileName(relativePath),
            MediaKind.Image,
            DateTimeOffset.Parse("2026-10-24T12:00:00Z"),
            4,
            RelativePath: relativePath,
            LifecycleVersion: lifecycleVersion);

    private static LibraryFolders Folders() =>
        new(
            Path.GetFullPath(Path.Combine(Path.GetTempPath(), "inbox")),
            Path.GetFullPath(Path.Combine(Path.GetTempPath(), "library")),
            Path.GetFullPath(Path.Combine(Path.GetTempPath(), "work")));
}

file sealed class FixedQueryStore(
    IReadOnlyList<LibraryAssetDto> cards,
    LibraryAssetDetailsDto? details = null) : ILibraryQueryStore
{
    public int SearchCount { get; private set; }
    public Task<IReadOnlyList<LibraryAssetDto>> SearchAsync(
        LibraryQuery query,
        CancellationToken cancellationToken)
    {
        SearchCount++;
        return Task.FromResult(cards);
    }

    public Task<LibraryAssetDetailsDto?> GetDetailsAsync(
        Guid assetId,
        CancellationToken cancellationToken) =>
        Task.FromResult(details);
}

// Simulates only the required store CAS; it is not a production DB or physical delete.
file sealed class VersionedRemovalStore(Guid assetId) : ILibraryMissingRecordStore
{
    public long LifecycleVersion { get; private set; } = 1;
    public bool Active { get; private set; } = true;
    public bool RecordExists { get; private set; } = true;
    public LibraryRemoveMissingRequest? LastRequest { get; private set; }
    public void Archive() { Active = false; LifecycleVersion++; }
    public void Restore() { Active = true; LifecycleVersion++; }
    public Task<LibraryRemoveMissingResult> RemoveAsync(LibraryRemoveMissingRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); LastRequest = request;
        if (!RecordExists || !Active || request.AssetId != assetId || request.ExpectedMetadataVersion != 4
            || request.ExpectedLifecycleVersion != LifecycleVersion || request.ExpectedRelativePath != "missing.jpg")
            return Task.FromResult(new LibraryRemoveMissingResult(false, LibraryMissingRemoveErrorCodes.VersionConflict));
        RecordExists = false;
        return Task.FromResult(new LibraryRemoveMissingResult(true, null));
    }
}

file sealed class FixedSettingsStore(LibraryFolders? folders)
    : IDirectorySettingsStore
{
    public Task<LibraryFolders?> LoadAsync(CancellationToken cancellationToken) =>
        Task.FromResult(folders);

    public Task SaveAsync(
        LibraryFolders value,
        CancellationToken cancellationToken) =>
        Task.CompletedTask;
}

file sealed class FixedAvailabilityProbe(
    params LibraryAssetAvailability[] states) : ILibraryAvailabilityProbe
{
    public ValueTask<IReadOnlyList<LibraryAssetAvailability>> ProbeAsync(
        string libraryDirectory,
        IReadOnlyList<string> relativePaths,
        CancellationToken cancellationToken) =>
        ValueTask.FromResult<IReadOnlyList<LibraryAssetAvailability>>(
            states.Length == 0
                ? Enumerable.Repeat(
                    LibraryAssetAvailability.ConfirmedMissing,
                    relativePaths.Count).ToArray()
                : states);
}

file sealed class FixedRemovalStore(
    LibraryRemoveMissingResult? fixedResult = null) : ILibraryMissingRecordStore
{
    public int CallCount { get; private set; }

    public Task<LibraryRemoveMissingResult> RemoveAsync(
        LibraryRemoveMissingRequest request,
        CancellationToken cancellationToken)
    {
        CallCount++;
        return Task.FromResult(
            fixedResult ?? new LibraryRemoveMissingResult(true, null));
    }
}

file sealed class RecordingNotifier : ILibraryActivityNotifier
{
    public event EventHandler<LibraryActivityEventArgs>? Changed;

    public LibraryActivityKind Kind { get; private set; }

    public IReadOnlyList<Guid> AssetIds { get; private set; } = [];

    public void Publish(
        LibraryActivityKind kind,
        IReadOnlyList<Guid> assetIds)
    {
        Kind = kind;
        AssetIds = assetIds.ToArray();
        Changed?.Invoke(this, new LibraryActivityEventArgs(kind, assetIds));
    }
}
