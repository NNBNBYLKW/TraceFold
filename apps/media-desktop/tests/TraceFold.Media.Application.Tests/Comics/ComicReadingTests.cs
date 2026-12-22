using System.Globalization;
using TraceFold.Media.Application.Comics;
using Xunit;

namespace TraceFold.Media.Application.Tests.Comics;

public sealed class ComicReadingTests
{
    [Theory]
    [InlineData("en-US")]
    [InlineData("tr-TR")]
    [InlineData("zh-CN")]
    public void Natural_order_is_deterministic_with_unbounded_numeric_runs(string culture)
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            string[] names = ["chapter10/2.png", "chapter2/10.png", "chapter2/02.png", "chapter2/2.png",
                "chapter2/0000000000000000000000000000000000000003.png"];
            Assert.Equal(new[] { "chapter2/2.png", "chapter2/02.png",
                "chapter2/0000000000000000000000000000000000000003.png", "chapter2/10.png", "chapter10/2.png" },
                names.OrderBy(name => name, ComicNaturalOrder.Instance));
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public async Task Custom_and_natural_orders_use_store_and_preserve_page_identity_and_progress()
    {
        ComicVolumeState original = Volume();
        var store = new MemoryStore(original);
        var service = new ComicReadingService(store, new Source(store.Binding));
        Guid[] reversed = original.DisplayPageIds.Reverse().ToArray();

        ComicWriteResult changed = await service.SetCustomOrderAsync(original.AssetId,
            original.SourceVersionId, original.Manifest.SourceSha256, 0, reversed, TestContext.Current.CancellationToken);

        Assert.True(changed.Applied);
        Assert.Equal(reversed, changed.State!.DisplayPageIds);
        Assert.Equal(original.Progress, changed.State.Progress);
        Assert.Equal(original.Manifest.Pages, changed.State.Manifest.Pages);
        ComicWriteResult restored = await service.SetNaturalOrderAsync(original.AssetId,
            original.SourceVersionId, original.Manifest.SourceSha256, 1, TestContext.Current.CancellationToken);
        Assert.Equal(original.Manifest.NaturalPageIds, restored.State!.DisplayPageIds);
        Assert.Equal(original.Progress, restored.State.Progress);
        Assert.Equal(2, store.Writes);
    }

    [Fact]
    public async Task Invalid_order_or_source_version_never_reaches_store_write()
    {
        ComicVolumeState volume = Volume();
        var store = new MemoryStore(volume);
        var service = new ComicReadingService(store, new Source(store.Binding));
        ComicWriteResult invalid = await service.SetCustomOrderAsync(volume.AssetId,
            volume.SourceVersionId, volume.Manifest.SourceSha256, 0, [volume.DisplayPageIds[0], volume.DisplayPageIds[0]],
            TestContext.Current.CancellationToken);
        ComicWriteResult changed = await service.SetNaturalOrderAsync(volume.AssetId,
            volume.SourceVersionId, new string('B', 64), 0, TestContext.Current.CancellationToken);
        Assert.Equal(ComicWriteStatus.InvalidOrder, invalid.Status);
        Assert.Equal(ComicWriteStatus.SourceChanged, changed.Status);
        Assert.Equal(0, store.Writes);
    }

    [Fact]
    public void Page_ids_are_source_version_and_original_entry_identity_not_display_position()
    {
        string sha = new('A', 64);
        Guid first = ComicPageIdentity.Create(sha, 4, "02.png");
        Assert.Equal(first, ComicPageIdentity.Create(sha.ToLowerInvariant(), 4, "02.png"));
        Assert.NotEqual(first, ComicPageIdentity.Create(new string('B', 64), 4, "02.png"));
        Assert.NotEqual(first, ComicPageIdentity.Create(sha, 5, "02.png"));
        Assert.NotEqual(first, ComicPageIdentity.Create(sha, 4, "2.png"));
    }

    [Fact]
    public void Mixed_space_store_and_page_source_are_rejected_before_use()
    {
        var store = new MemoryStore(Volume());
        string parent = Path.GetDirectoryName(store.Binding.DatabasePath)!;
        var other = new ComicLibraryBinding(Path.Combine(parent, "other.db"), store.Binding.LibraryRoot);
        ComicException failure = Assert.Throws<ComicException>(() => new ComicReadingService(store, new Source(other)));
        Assert.Equal(ComicErrorCode.ContextMismatch, failure.Code);
    }

    [Fact]
    public async Task Metadata_unavailable_is_neither_opened_nor_forwarded_to_metadata_write()
    {
        ComicVolumeState value = Volume();
        var unavailable = new ComicVolumeState(value.AssetId, value.LibraryRelativePath, value.Manifest,
            value.OrderKind, value.DisplayPageIds, value.OrderVersion, value.Progress, value.SourceVersionId,
            status: ComicVolumeStatus.MetadataUnavailable);
        var store = new MemoryStore(unavailable);
        var service = new ComicReadingService(store, new Source(store.Binding));

        ComicException open = await Assert.ThrowsAsync<ComicException>(() => service.OpenAsync(value.AssetId,
            TestContext.Current.CancellationToken));
        ComicWriteResult write = await service.SetNaturalOrderAsync(value.AssetId, value.SourceVersionId,
            value.Manifest.SourceSha256, value.OrderVersion, TestContext.Current.CancellationToken);

        Assert.Equal(ComicErrorCode.SourceChanged, open.Code);
        Assert.Equal(ComicWriteStatus.SourceChanged, write.Status);
        Assert.Equal(0, store.Writes);
    }

    [Fact]
    public async Task Directory_volume_opens_common_pages_and_order_progress_preserve_original_utc_facts()
    {
        var token = TestContext.Current.CancellationToken;
        string sha = new('C', 64);
        ComicContentPage[] pages = new[] { "10.png", "2.png" }.Select((name, index) => new ComicContentPage(
            ComicDirectoryIdentity.PageId(name, sha), name, index, ComicImageFormat.Png, 3, sha, 1, 1, null)).ToArray();
        var time = ComicSourceTimeFacts.FromOriginalDirectoryUtc(new DateTime(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc));
        ComicSourceManifest manifest = ComicSourceManifest.FromDirectory(
            pages.Select(page => new ComicDirectoryFile(page.RelativePath, page.ContentLength, sha)), [], pages,
            new Dictionary<Guid, ComicSourceTimeFacts> { [pages[0].PageId] = time });
        var original = new ComicVolumeState(Guid.NewGuid(), "volume", manifest, ComicOrderKind.Source,
            pages.Select(page => page.PageId), 0, new(pages[0].PageId, .25, false, 0), Guid.NewGuid());
        var store = new MemoryStore(original);
        var source = new GenericSource(store.Binding);
        var service = new ComicReadingService(store, source);

        await using (ComicReadSession opened = await service.OpenAsync(original.AssetId, token))
        {
            Assert.Same(manifest, opened.Volume.SourceManifest);
            Assert.Same(manifest, opened.Pages.Manifest);
            await using ComicPageContent content = await opened.Pages.OpenPageAsync(pages[0].PageId, token);
            Assert.False(content.Content.CanWrite);
            Assert.Equal(pages[0].PageId, content.PageId);
        }
        ComicWriteResult reordered = await service.SetNaturalOrderAsync(original.AssetId, original.SourceVersionId,
            manifest.SourceSha256, 0, token);
        Assert.Equal(manifest.NaturalPageIds, reordered.State!.DisplayPageIds);
        Assert.Equal(original.Progress, reordered.State.Progress);
        ComicWriteResult progressed = await service.SetProgressAsync(original.AssetId, original.SourceVersionId,
            manifest.SourceSha256, 0, pages[1].PageId, .5, false, token);
        Assert.Equal(pages[1].PageId, progressed.State!.Progress.CurrentPageId);
        Assert.Same(manifest, progressed.State.SourceManifest);
        Assert.Equal(time, progressed.State.SourceManifest.GetPageTime(pages[0].PageId));
        Assert.Equal(ComicSourceTimeFacts.Unknown, progressed.State.SourceManifest.GetPageTime(pages[1].PageId));
        Assert.All(progressed.State.SourceManifest.Pages, page => Assert.Null(page.Zip));
        Assert.Equal(ComicSourceKind.ImageDirectory, progressed.State.SourceKind);
        Assert.Equal(1, source.Opens);
        Assert.True(source.Disposed);
        int writes = store.Writes;
        Assert.Equal(ComicWriteStatus.SourceChanged, (await service.SetSourceOrderAsync(original.AssetId,
            Guid.NewGuid(), manifest.SourceSha256, reordered.State.OrderVersion, token)).Status);
        Assert.Equal(writes, store.Writes);
        Assert.Equal(ComicErrorCode.ArchiveUnsupported,
            Assert.Throws<ComicException>(() => { _ = progressed.State.Manifest; }).Code);
    }

    [Fact]
    public void Versioned_directory_history_keeps_common_manifest_and_cbz_compatibility_keeps_v1_ids()
    {
        ComicVolumeState archive = Volume();
        Assert.Same(archive.Manifest, archive.SourceManifest.Archive);
        Assert.Equal(archive.Manifest.Pages.Select(page => page.PageId),
            archive.SourceManifest.Pages.Select(page => page.PageId));
        string sha = new('D', 64);
        Guid id = ComicDirectoryIdentity.PageId("1.png", sha);
        ComicSourceManifest manifest = ComicSourceManifest.FromDirectory([new("1.png", 1, sha)], [],
            [new(id, "1.png", 0, ComicImageFormat.Png, 1, sha, 1, 1, null)]);
        ComicSourceVersionState history = ComicSourceVersionState.FromSource(Guid.NewGuid(), manifest,
            ComicOrderKind.Source, [id], 4, 7, new(id, .3, false, 2), [], []);
        Assert.Same(manifest, history.SourceManifest);
        Assert.Null(history.Manifest);
        Assert.Equal(ComicSourceKind.ImageDirectory, history.SourceKind);
        Assert.Equal(id, history.Progress!.CurrentPageId);
        Assert.Equal(ComicSourceKind.Unknown, new ComicSourceVersionState(Guid.NewGuid(), null,
            ComicOrderKind.Custom, [], 0, 0, null, [], ["unavailable"]).SourceKind);
    }

    private static ComicVolumeState Volume()
    {
        string sha = new('A', 64);
        ComicPageManifest[] pages = new[] { "10.png", "2.png" }.Select((name, index) =>
            new ComicPageManifest(ComicPageIdentity.Create(sha, index, name), index, index,
                name, ComicImageFormat.Png, 64, 64, 0, 1, 1)).ToArray();
        var manifest = new ComicArchiveManifest(sha, 128, pages);
        return new(Guid.NewGuid(), "book.cbz", manifest, ComicOrderKind.Natural, manifest.NaturalPageIds, 0,
            new(manifest.NaturalPageIds[0], .35, false, 2), Guid.NewGuid());
    }

    private sealed class Source(ComicLibraryBinding binding) : IComicPageSource
    {
        public ComicLibraryBinding Binding => binding;
        public Task<IComicPageSession> OpenAsync(ComicVolumeState volume, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("fixture.page_source_not_requested");
    }
    private sealed class GenericSource(ComicLibraryBinding binding) : IComicPageSource
    {
        public ComicLibraryBinding Binding => binding;
        public int Opens { get; private set; }
        public bool Disposed { get; private set; }
        public Task<IComicPageSession> OpenAsync(ComicVolumeState volume, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("fixture.directory_must_not_use_archive_entry");
        public Task<IComicSourceSession> OpenSourceAsync(ComicVolumeState volume, CancellationToken cancellationToken)
        {
            Opens++;
            return Task.FromResult<IComicSourceSession>(new Session(volume.SourceManifest, () => Disposed = true));
        }
        private sealed class Session(ComicSourceManifest manifest, Action close) : IComicSourceSession
        {
            public ComicSourceManifest Manifest => manifest;
            public Task<ComicPageContent> OpenPageAsync(Guid pageId, CancellationToken cancellationToken)
            {
                ComicContentPage page = manifest.Pages.Single(value => value.PageId == pageId);
                return Task.FromResult(new ComicPageContent(pageId, page.Format, page.Width, page.Height,
                    new MemoryStream(new byte[] { 1, 2, 3 }, writable: false)));
            }
            public ValueTask DisposeAsync() { close(); return ValueTask.CompletedTask; }
        }
    }
    private sealed class MemoryStore(ComicVolumeState volume) : IComicReadingStore
    {
        private ComicVolumeState _state = volume;
        public int Writes { get; private set; }
        public ComicLibraryBinding Binding { get; } = new(Path.Combine(AppContext.BaseDirectory, "fixture.db"),
            Path.Combine(AppContext.BaseDirectory, "library"));
        public Task<ComicVolumeState?> LoadAsync(Guid assetId, CancellationToken cancellationToken) => Task.FromResult<ComicVolumeState?>(_state);
        public Task<ComicWriteResult> SetOrderAsync(Guid assetId, Guid expectedSourceVersionId, string expectedSourceSha256, long expectedOrderVersion,
            ComicOrderKind kind, IReadOnlyList<Guid> pageIds, CancellationToken cancellationToken)
        {
            Writes++;
            _state = new(assetId, _state.LibraryRelativePath, _state.SourceManifest, kind, pageIds,
                expectedOrderVersion + 1, _state.Progress, expectedSourceVersionId);
            return Task.FromResult(new ComicWriteResult(ComicWriteStatus.Applied, _state));
        }
        public Task<ComicWriteResult> SetProgressAsync(Guid assetId, Guid expectedSourceVersionId, string expectedSourceSha256, long expectedProgressVersion,
            Guid pageId, double pageOffset, bool completed, CancellationToken cancellationToken)
        {
            Writes++;
            _state = new(assetId, _state.LibraryRelativePath, _state.SourceManifest, _state.OrderKind, _state.DisplayPageIds,
                _state.OrderVersion, new(pageId, pageOffset, completed, expectedProgressVersion + 1), expectedSourceVersionId);
            return Task.FromResult(new ComicWriteResult(ComicWriteStatus.Applied, _state));
        }
        public Task<ComicWriteResult> MoveHistoryAsync(Guid assetId, Guid version, string sha, long orderVersion,
            long historyVersion, bool redo, CancellationToken token) => throw new NotSupportedException();
        public Task<ComicWriteResult> SaveBookmarkAsync(Guid assetId, Guid version, string sha, long historyVersion,
            ComicBookmark bookmark, CancellationToken token) => throw new NotSupportedException();
        public Task<ComicWriteResult> RenameBookmarkAsync(Guid assetId, Guid version, string sha, long historyVersion,
            ComicBookmark expectedBookmark, string label, CancellationToken token) => throw new NotSupportedException();
        public Task<ComicWriteResult> DeleteBookmarkAsync(Guid assetId, Guid version, string sha, long historyVersion,
            Guid bookmarkId, CancellationToken token) => throw new NotSupportedException();
        public Task<IReadOnlyList<ComicOrderSnapshot>> LoadHistoryAsync(Guid assetId, Guid version, CancellationToken token) => throw new NotSupportedException();
        public Task<ComicReconciliationFacts?> LoadReconciliationAsync(Guid assetId, Guid id, CancellationToken token) => throw new NotSupportedException();
        public Task<ComicCandidatePage> LoadMappingCandidatesAsync(Guid assetId, Guid id, Guid oldPageId,
            int offset, int count, CancellationToken token) => throw new NotSupportedException();
        public Task<ComicWriteResult> ResolveReconciliationAsync(Guid assetId, ComicResolveRequest request,
            CancellationToken token) => throw new NotSupportedException();
    }
}
